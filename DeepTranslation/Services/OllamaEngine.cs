using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json.Nodes;
using DeepTranslation.Models;

namespace DeepTranslation.Services;

/// <summary>
/// 서명된 Ollama를 슬림하게 임베드한 대체 내장 엔진.
/// 공식 standalone zip에서 Vulkan+CPU 추론에 필요한 최소 파일만 추출해(약 119MB) ollama.exe를
/// 자식 프로세스로 기동하고, OpenAI 호환 API 주소(baseUrl)를 제공한다.
/// 스마트 앱 컨트롤(SAC)이 켜져 무서명 llama.cpp가 차단되는 PC의 대안이다.
/// 기존 EmbeddedEngine과 동일한 온디맨드 기동·유휴 언로드 수명주기를 따른다.
/// </summary>
public static class OllamaEngine
{
    // Ollama 릴리스 버전 고정 — 자산 URL·설치 폴더 이름에 함께 쓰인다
    public const string OllamaVersion = "v0.32.1";
    private const string OllamaZipUrl =
        $"https://github.com/ollama/ollama/releases/download/{OllamaVersion}/ollama-windows-amd64.zip";

    // 위 자산의 SHA-256·크기 (무결성 검증의 기준값). 값은 v0.32.1 릴리스 API의 자산 digest다.
    // 약 1.4GB 파일이라 직접 내려받아 로컬에서 교차 확인하지는 않았다.
    // OllamaVersion을 올릴 때는 두 값도 함께 갱신해야 한다 (어긋나면 설치가 무결성 오류로 실패한다).
    private const string OllamaZipSha256 = "d5abdc21b64ee928d3c92880ac22da5e5b0a46b8b07179791dd8c711b35f8397";
    private const long OllamaZipSize = 1503028949;

    // 서버는 /api/version에 즉시 응답한다(모델 로드는 첫 추론 때). 넉넉히 잡는다.
    private const int HealthTimeoutSeconds = 60;

    private static readonly object Sync = new();
    private static readonly HttpClient HealthHttp = new() { Timeout = TimeSpan.FromSeconds(2) };

    private static Process? _proc;
    private static StreamWriter? _log;
    private static string _modelId = "";   // 카탈로그 Id (settings.EmbeddedModelId와 비교)
    private static string _baseUrl = "";
    private static Timer? _idleTimer;
    private static int _idleMinutes = 5;
    private static long _lastActivityTick;
    private static int _activeRequests; // 스트리밍 중인 번역 요청 수 — 0일 때만 유휴 종료한다 (BeginRequest/EndRequest)

    private static string AppDataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeepTranslation");
    private static string OllamaRootDir => Path.Combine(AppDataDir, "ollama");
    private static string BinDir => Path.Combine(OllamaRootDir, OllamaVersion);
    private static string ModelsDir => Path.Combine(AppDataDir, "ollama-models");
    private static string HomeDir => Path.Combine(AppDataDir, "ollama-home");
    private static string LogPath => Path.Combine(AppDataDir, "ollama.log");

    /// <summary>Ollama 모델명은 카탈로그 Id 앞에 "dt-"를 붙인다 (사용자의 다른 모델과 충돌 방지).</summary>
    public static string OllamaModelName(string catalogId) => "dt-" + catalogId;

    /// <summary>현재 실행 중인 엔진의 모델 Id. 실행 중이 아니면 빈 문자열.</summary>
    public static string RunningModelId
    {
        get { lock (Sync) return _proc is { HasExited: false } ? _modelId : ""; }
    }

    /// <summary>
    /// 내장 엔진으로 Ollama를 써야 하는지 여부(사용자 선택 없이 자동 결정).
    /// 스마트 앱 컨트롤(SAC)이 켜져 무서명 llama.cpp가 차단되는 PC에서만 서명된 Ollama로 전환한다.
    /// </summary>
    public static bool UseOllamaBackend => EmbeddedEngine.IsSmartAppControlOn;

    /// <summary>
    /// 설정된 내장 모델로 ollama serve가 떠 있도록 보장하고 baseUrl(스킴+호스트, /v1 없음)을 반환한다.
    /// 같은 모델로 이미 실행 중이면 즉시 반환. 바이너리·모델 등록은 최초 1회 자동 수행.
    /// 반환한 baseUrl에 LmStudioClient가 "/v1/chat/completions"를 붙여 그대로 호출한다.
    /// </summary>
    public static async Task<string> EnsureRunningAsync(AppSettings settings, Action<string>? onStatus, CancellationToken ct)
    {
        var model = EmbeddedEngine.ResolveModel(settings);

        lock (Sync)
        {
            _idleMinutes = settings.IdleUnloadMinutes;
            if (_proc is { HasExited: false } && _modelId == model.Id)
            {
                ResetIdleTimerLocked();
                return _baseUrl;
            }
        }

        Stop(); // 다른 모델이 떠 있으면 내리고 새로 기동

        string exe = await EnsureBinaryAsync(onStatus, ct);
        Directory.CreateDirectory(ModelsDir);
        Directory.CreateDirectory(HomeDir);

        int port = GetFreePort();
        string baseUrl = $"http://127.0.0.1:{port}";
        onStatus?.Invoke(UiText.Get("engine.status.preparing"));

        var (proc, log) = StartServe(exe, port);
        try
        {
            await WaitForServerAsync(proc, baseUrl, ct);            // /api/version 폴링으로 기동 확인
            await EnsureModelAsync(exe, model, port, onStatus, ct); // dt-<id> 등록 + 미참조 blob 정리 (최초 1회)
        }
        catch
        {
            KillQuiet(proc, log); // 기동/등록 실패 — 뜨다 만 프로세스를 정리하고 전파
            throw;
        }

        lock (Sync)
        {
            _proc = proc;
            _log = log;
            _modelId = model.Id;
            _baseUrl = baseUrl;
            ResetIdleTimerLocked();
            return _baseUrl;
        }
    }

    /// <summary>
    /// 번역 요청이 시작됐음을 알린다. 돌려준 값을 Dispose할 때까지 유휴 종료가 일어나지 않는다.
    /// 마지막 요청이 끝나면(성공·실패·취소 모두) 유휴 타이머가 그 시점부터 다시 걸린다. using이나 finally로 반드시 해제한다.
    /// </summary>
    public static IDisposable BeginRequest()
    {
        lock (Sync)
        {
            _activeRequests++;
            _idleTimer?.Dispose(); // 걸려 있던 타이머는 멈춘다 (콜백도 진행 중 요청을 다시 확인한다)
            _idleTimer = null;
        }
        return new EngineRequestScope(EndRequest);
    }

    private static void EndRequest()
    {
        lock (Sync)
        {
            if (_activeRequests > 0) _activeRequests--;
            if (_activeRequests == 0 && _proc is { HasExited: false }) ResetIdleTimerLocked();
        }
    }

    /// <summary>진행 중인 번역 요청 수 (자체 검사용).</summary>
    internal static int ActiveRequests
    {
        get { lock (Sync) return _activeRequests; }
    }

    /// <summary>설정 변경 반영 — 내장 모드가 아니거나 선택 모델이 실행 중 모델과 다르면 엔진을 내린다.</summary>
    public static void ApplySettings(AppSettings settings)
    {
        lock (Sync)
        {
            if (_proc == null) return;
            _idleMinutes = settings.IdleUnloadMinutes;
            if (settings.EngineMode != "Embedded" || ModelCatalog.Resolve(settings)?.Id != _modelId)
                StopLocked();
            else
                ResetIdleTimerLocked(); // 유휴 시간 변경 즉시 반영
        }
    }

    /// <summary>엔진 프로세스를 종료하고 메모리를 회수한다. 앱 종료·모델 전환·백엔드 전환·유휴 언로드에서 호출.</summary>
    public static void Stop()
    {
        lock (Sync) StopLocked();
    }

    private static void StopLocked()
    {
        _idleTimer?.Dispose();
        _idleTimer = null;
        if (_proc != null)
        {
            // 트리 kill 필수 — serve만 죽이면 자식 러너(llama-server.exe)가 VRAM을 계속 점유한다
            try { if (!_proc.HasExited) { _proc.Kill(entireProcessTree: true); _proc.WaitForExit(3000); } } catch { }
            try { _proc.Dispose(); } catch { }
            _proc = null;
        }
        try { _log?.Dispose(); } catch { }
        _log = null;
        _modelId = "";
        _baseUrl = "";
    }

    // ---- 기동 ----

    private static (Process proc, StreamWriter log) StartServe(string exe, int port)
    {
        var psi = new ProcessStartInfo(exe, "serve")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        ApplyEnv(psi, port);

        var proc = new Process { StartInfo = psi };
        var log = new StreamWriter(new FileStream(LogPath, FileMode.Create, FileAccess.Write, FileShare.Read))
        { AutoFlush = true };
        void WriteLog(string? line)
        {
            if (line == null) return;
            lock (log) { try { log.WriteLine(line); } catch { } } // 종료 후 늦게 도착한 줄은 무시
        }
        proc.OutputDataReceived += (_, e) => WriteLog(e.Data);
        proc.ErrorDataReceived += (_, e) => WriteLog(e.Data);

        try
        {
            proc.Start();
            ChildJob.Attach(proc); // 앱이 죽으면 엔진도 함께 종료
        }
        catch (Exception ex)
        {
            log.Dispose();
            throw new LmStudioException(UiText.Format("engine.err.ollama.launch", ex.Message), ex);
        }
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();
        return (proc, log);
    }

    private static async Task WaitForServerAsync(Process proc, string baseUrl, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        while (sw.Elapsed.TotalSeconds < HealthTimeoutSeconds)
        {
            ct.ThrowIfCancellationRequested();
            if (proc.HasExited)
                throw new LmStudioException(UiText.Get("engine.err.ollama.exited") + "\n\n" + TailLog());

            try
            {
                using var resp = await HealthHttp.GetAsync($"{baseUrl}/api/version", ct);
                if (resp.IsSuccessStatusCode) return;
            }
            catch (HttpRequestException) { }                                       // 아직 리슨 전 — 재시도
            catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }   // 요청 타임아웃 — 재시도

            await Task.Delay(250, ct);
        }
        throw new LmStudioException(UiText.Get("engine.err.ollama.timeout") + "\n\n" + TailLog());
    }

    // ---- 모델 프로비저닝 (기존 GGUF 재활용) ----

    private static async Task EnsureModelAsync(string exe, ModelCatalog.ModelInfo model, int port,
        Action<string>? onStatus, CancellationToken ct)
    {
        string ollamaModel = OllamaModelName(model.Id);
        if (File.Exists(ManifestPath(ollamaModel))) return; // 이미 등록됨 — 재생성 불필요

        onStatus?.Invoke(UiText.Get("engine.status.registering"));
        // ponytail: qwen3.5는 thinking 기본 켜짐 — llama.cpp 경로는 chat-template-kwargs로 끄지만
        // Ollama 경로(SAC PC)는 미검증. SAC PC에서 qwen3.5가 무응답이면 여기서 think 끄기를 구현할 것
        // 임시 Modelfile: 기존에 내려받은 GGUF를 그대로 가져온다(create가 blob 저장소로 복사)
        string modelfile = Path.Combine(OllamaRootDir, "Modelfile.tmp");
        // ponytail: num_ctx는 최초 등록 시에만 반영 — 이미 등록된 모델은 설정 창에서 삭제 후 재등록해야 바뀐다
        await File.WriteAllTextAsync(modelfile, $"FROM \"{model.FilePath}\"\nPARAMETER num_ctx {App.Settings.ContextSize}\n", ct);
        try
        {
            await RunClientAsync(exe, $"create {ollamaModel} -f \"{modelfile}\"", port, ct);
        }
        finally
        {
            try { File.Delete(modelfile); } catch { }
        }
        PruneUnreferencedBlobs();
    }

    // create/list 같은 클라이언트 명령을 우리 서버(전용 포트)에 대해 실행하고 종료를 기다린다.
    private static async Task RunClientAsync(string exe, string args, int port, CancellationToken ct)
    {
        var psi = new ProcessStartInfo(exe, args)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            WorkingDirectory = Path.GetDirectoryName(exe)!,
        };
        ApplyEnv(psi, port);

        using var proc = Process.Start(psi)
            ?? throw new LmStudioException(UiText.Get("engine.err.ollama.client"));
        // 두 스트림을 동시에 드레인한다 — 순차로 읽으면 한쪽 파이프 버퍼가 찰 때 교착될 수 있다
        var stderrTask = proc.StandardError.ReadToEndAsync(ct);
        var stdoutTask = proc.StandardOutput.ReadToEndAsync(ct);
        await proc.WaitForExitAsync(ct);
        string stderr = await stderrTask;
        string stdout = await stdoutTask;
        if (proc.ExitCode != 0)
        {
            string detail = stderr.Trim().Length > 0 ? stderr.Trim() : stdout.Trim();
            throw new LmStudioException(UiText.Format("engine.err.ollama.register", detail));
        }
    }

    // create는 (원본 GGUF 바이트 사본 blob + 메타 재작성 변환 레이어 blob) 두 개를 만들고,
    // 매니페스트는 변환 레이어만 참조한다. 어떤 매니페스트도 참조하지 않는 blob을 지워 중복(약 2.5GB)을
    // 회수한다. 저장소의 모든 매니페스트를 훑으므로 다른 dt-모델이 참조하는 blob은 보존된다.
    private static void PruneUnreferencedBlobs()
    {
        try
        {
            string manifestsRoot = Path.Combine(ModelsDir, "manifests");
            string blobsDir = Path.Combine(ModelsDir, "blobs");
            if (!Directory.Exists(blobsDir) || !Directory.Exists(manifestsRoot)) return;

            var referenced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var mf in Directory.GetFiles(manifestsRoot, "*", SearchOption.AllDirectories))
            {
                try
                {
                    var node = JsonNode.Parse(File.ReadAllText(mf));
                    AddDigest(referenced, node?["config"]);
                    if (node?["layers"] is JsonArray layers)
                        foreach (var layer in layers) AddDigest(referenced, layer);
                }
                catch { /* 매니페스트가 아니거나 파싱 실패한 파일은 건너뛴다 */ }
            }

            foreach (var blob in Directory.GetFiles(blobsDir))
                if (!referenced.Contains(Path.GetFileName(blob)))
                    try { File.Delete(blob); } catch { }
        }
        catch { /* prune 실패는 치명적이지 않음 — 디스크 여유만 덜 회수된다 */ }
    }

    private static void AddDigest(HashSet<string> set, JsonNode? node)
    {
        var digest = node?["digest"]?.GetValue<string>();
        if (!string.IsNullOrEmpty(digest)) set.Add(digest.Replace(':', '-')); // sha256:xxx -> sha256-xxx (파일명)
    }

    private static string ManifestPath(string ollamaModel) => Path.Combine(
        ModelsDir, "manifests", "registry.ollama.ai", "library", ollamaModel, "latest");

    // ---- 바이너리 준비 (슬림 추출) ----

    /// <summary>엔진 바이너리(ollama.exe)가 이미 설치돼 있는지 여부.</summary>
    public static bool IsBinaryInstalled => FindOllamaExe(BinDir) != null;

    /// <summary>
    /// 엔진 바이너리를 내려받아 설치한다 (설정 창의 사전 다운로드용, 이미 설치돼 있으면 즉시 반환).
    /// 공식 zip(약 1.4GB)을 받아 SHA-256을 확인한 뒤 슬림 집합(약 119MB)만 풀고 zip은 삭제한다.
    /// 해시가 어긋나면 zip을 지우고 IntegrityException으로 실패한다 (압축은 풀지 않는다).
    /// onProgress에는 ModelDownloader의 (받은 바이트, 전체 바이트)가 그대로 전달된다.
    /// </summary>
    public static async Task DownloadBinaryAsync(Action<long, long>? onProgress, CancellationToken ct)
    {
        if (IsBinaryInstalled) return;

        Directory.CreateDirectory(BinDir);
        string zipPath = Path.Combine(OllamaRootDir, "ollama-windows-amd64.zip");
        await IntegrityCheck.DownloadAsync(OllamaZipUrl, zipPath, OllamaZipSize, onProgress,
            UiText.Get("engine.download.failed"), discardPartial: false, ct); // .part는 남겨 다음 시도에서 이어받는다(1.4GB)

        // 압축을 풀기 전에 SHA-256을 비교한다. 어긋나면 zip을 지우고 실패시킨다.
        if (!await IntegrityCheck.VerifyAsync(zipPath, OllamaZipSha256, ct))
            throw new IntegrityException(UiText.Get("engine.integrity.mismatch"));

        // 추출은 CPU/IO 작업 — UI 스레드에서 호출돼도 창이 멎지 않게 스레드 풀에서 수행한다
        try
        {
            await Task.Run(() => ExtractSlim(zipPath, BinDir), ct);
        }
        catch (InvalidDataException)
        {
            try { File.Delete(zipPath); } catch { } // 안전하지 않은 경로가 든 zip은 남기지 않는다
            throw;
        }
        try { File.Delete(zipPath); } catch { }

        if (!IsBinaryInstalled)
            throw new LmStudioException(UiText.Get("engine.err.ollama.noexe"));
    }

    /// <summary>ollama.exe 경로를 반환한다. 없으면 최초 1회 내려받는다 (번역 경로의 문자열 상태 어댑터).</summary>
    private static async Task<string> EnsureBinaryAsync(Action<string>? onStatus, CancellationToken ct)
    {
        string? exe = FindOllamaExe(BinDir);
        if (exe != null) return exe;

        onStatus?.Invoke(UiText.Get("engine.status.downloading"));
        await DownloadBinaryAsync(
            (received, _) => onStatus?.Invoke(UiText.Format("engine.status.downloading.mb", received / 1048576)), ct);
        onStatus?.Invoke(UiText.Get("engine.status.preparing"));
        return FindOllamaExe(BinDir)!; // DownloadBinaryAsync가 존재를 보장한다
    }

    // GPU 벤더별 대용량 백엔드(cuda_v*·rocm·mlx)는 건너뛰고 Vulkan+CPU 추론에 필요한 파일만 푼다.
    // CUDA 약 1.28GB를 애초에 디스크에 쓰지 않아 결과는 약 119MB(39개 파일)가 된다.
    // 엔트리 경로가 destDir 밖(.., 절대 경로, 드라이브 문자)을 가리키면 아무것도 쓰기 전에 InvalidDataException으로 실패한다.
    // (해시로 zip을 이미 확인했지만, 파일을 쓰는 코드는 스스로도 경로를 막는다.)
    private static void ExtractSlim(string zipPath, string destDir)
    {
        string root = Path.GetFullPath(destDir).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        using var archive = ZipFile.OpenRead(zipPath);

        // 먼저 모든 대상 경로를 검사한다 — 중간에 실패해 반쯤 풀린 설치가 남지 않게 한다
        var jobs = new List<(ZipArchiveEntry Entry, string Target)>();
        foreach (var entry in archive.Entries)
        {
            if (entry.Name.Length == 0) continue; // 디렉터리 엔트리
            string rel = entry.FullName.Replace('\\', '/');
            if (IsExcludedBackend(rel)) continue;

            string target = Path.GetFullPath(Path.Combine(destDir, rel.Replace('/', Path.DirectorySeparatorChar)));
            if (!target.StartsWith(root, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException(UiText.Format("engine.err.zip.unsafe", entry.FullName));
            jobs.Add((entry, target));
        }

        foreach (var (entry, target) in jobs)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            entry.ExtractToFile(target, overwrite: true);
        }
    }

    private static bool IsExcludedBackend(string relPath) =>
        relPath.Contains("/cuda_", StringComparison.OrdinalIgnoreCase) ||
        relPath.Contains("/rocm", StringComparison.OrdinalIgnoreCase) ||
        relPath.Contains("/mlx", StringComparison.OrdinalIgnoreCase);

    private static string? FindOllamaExe(string dir)
    {
        if (!Directory.Exists(dir)) return null;
        return Directory.GetFiles(dir, "ollama.exe", SearchOption.AllDirectories).FirstOrDefault();
    }

    // ---- 유틸 ----

    private static void ApplyEnv(ProcessStartInfo psi, int port)
    {
        // 전용 포트·격리된 모델 저장소, ollama.com 조회 억제, 홈(키·캐시)을 앱 데이터 하위로 격리
        psi.Environment["OLLAMA_HOST"] = $"127.0.0.1:{port}";
        psi.Environment["OLLAMA_MODELS"] = ModelsDir;
        psi.Environment["OLLAMA_NO_CLOUD"] = "1";
        psi.Environment["USERPROFILE"] = HomeDir;
        psi.Environment["HOME"] = HomeDir;
    }

    private static void KillQuiet(Process proc, StreamWriter log)
    {
        try { if (!proc.HasExited) { proc.Kill(entireProcessTree: true); proc.WaitForExit(3000); } } catch { }
        try { proc.Dispose(); } catch { }
        lock (log) { try { log.Dispose(); } catch { } }
    }

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    // 유휴 타이머 리셋. 경과 시 프로세스 트리를 내려 RAM/VRAM을 회수한다.
    // 요청이 진행 중이면 걸지 않는다 — 마지막 요청이 끝날 때 EndRequest가 다시 건다.
    private static void ResetIdleTimerLocked()
    {
        _lastActivityTick = Environment.TickCount64;
        _idleTimer?.Dispose();
        _idleTimer = null;
        if (_idleMinutes <= 0 || _activeRequests > 0) return; // 0 = 언로드 안 함
        _idleTimer = new Timer(OnIdleTimer, null, TimeSpan.FromMinutes(_idleMinutes), Timeout.InfiniteTimeSpan);
    }

    private static void OnIdleTimer(object? state)
    {
        lock (Sync)
        {
            if (!EmbeddedEngine.ShouldUnloadIdle(_proc != null, _activeRequests, _idleMinutes, Environment.TickCount64, _lastActivityTick)) return;
            StopLocked();
        }
    }

    // 기동/등록 실패 원인 표시용 — 로그 파일 마지막 몇 줄
    private static string TailLog()
    {
        try
        {
            using var fs = new FileStream(LogPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs);
            var lines = new List<string>();
            while (reader.ReadLine() is { } line)
                if (line.Length > 0) lines.Add(line);
            return UiText.Format("engine.log.tail", LogPath) + "\n" + string.Join("\n", lines.TakeLast(6));
        }
        catch
        {
            return UiText.Format("engine.log.unreadable", LogPath);
        }
    }
}
