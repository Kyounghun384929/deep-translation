using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using DeepTranslation.Models;
using Microsoft.Win32;

namespace DeepTranslation.Services;

/// <summary>
/// llama.cpp의 llama-server.exe를 앱이 직접 관리하는 내장 번역 엔진.
/// 온디맨드로 기동해 OpenAI 호환 API 주소(baseUrl)를 제공하고,
/// 유휴 시간이 지나면 프로세스를 내려 RAM/VRAM을 완전히 회수한다.
/// </summary>
public static class EmbeddedEngine
{
    // 앱에 고정된 llama.cpp 릴리스 태그 — 사용자가 업데이트하면 settings.LlamaVersion이 우선한다
    public const string DefaultTag = "b10066";
    // /releases/latest는 쓰지 않는다 — llama.cpp는 실제 빌드(bNNNN)를 모두 prerelease로 올리고, latest는 자산이 nightly-tag.txt뿐인 v1.x를 가리킨다.
    // 그래서 최근 릴리스 목록에서 bNNNN 중 가장 큰 번호를 직접 고른다 (SelectLatestTag).
    private const string ReleasesApi = "https://api.github.com/repos/ggml-org/llama.cpp/releases?per_page=30";
    private static string ReleaseByTagApi(string tag) =>
        $"https://api.github.com/repos/ggml-org/llama.cpp/releases/tags/{tag}";

    // 기본 태그 자산의 SHA-256·크기 (무결성 검증의 기준값).
    // 값은 해당 태그 릴리스 API의 자산 digest이고, 두 zip을 직접 내려받아 로컬에서 계산한 해시와 일치함을 확인했다.
    // DefaultTag를 올릴 때는 PinnedTag와 아래 네 값을 함께 갱신한다.
    // 자체 검사 engine-pin은 DefaultTag == PinnedTag, 해시 형식, 두 해시가 서로 다름만 확인한다 (값이 실제 릴리스와 같은지는 알 수 없다).
    // 값이 GitHub 릴리스의 digest·크기와 같은지는 release.yml의 "Check pinned engine hashes" 단계가 대조한다.
    private const string PinnedTag = "b10066";
    private const string PinnedVulkanSha256 = "57cb5dd3143b2814b8d1d14587867628bfb126536abfa7085ca9560c4919d998";
    private const long PinnedVulkanSize = 33271537;
    private const string PinnedCpuSha256 = "c4edaaf7f06652e57dd5cf302e719bbc761117e823b6bb3fa34b89945fb32b5f";
    private const long PinnedCpuSize = 18007237;

    /// <summary>코드에 고정된 기본 태그 자산의 (SHA-256, 크기). 고정값이 없는 태그면 null.</summary>
    internal static (string Sha256, long Size)? PinnedAsset(string tag, bool cpu) =>
        tag != PinnedTag ? null
        : cpu ? (PinnedCpuSha256, PinnedCpuSize)
        : (PinnedVulkanSha256, PinnedVulkanSize);

    /// <summary>
    /// 현재 사용할 llama.cpp 태그 — zip URL·설치 폴더 이름에 함께 쓰인다.
    /// 설정 파일 값은 폴더 경로에 들어가므로 bNNNN 형식일 때만 받아들이고, 아니면 기본 태그를 쓴다.
    /// </summary>
    public static string Tag => App.Settings.LlamaVersion is { } v && IsBuildTag(v) ? v : DefaultTag;

    /// <summary>llama.cpp 빌드 태그 형식인지 확인한다: "b" + 숫자 1~9자리 (예: b10066). 경로·URL에 안전한 문자만 허용한다.</summary>
    internal static bool IsBuildTag(string? tag) =>
        tag is { Length: >= 2 and <= 10 } && tag[0] == 'b' && tag.AsSpan(1).IndexOfAnyExcept("0123456789") < 0;

    private static string ZipName(string tag, bool cpu) => $"llama-{tag}-bin-win-{(cpu ? "cpu" : "vulkan")}-x64.zip";
    private static string ZipUrl(string tag, bool cpu) =>
        $"https://github.com/ggml-org/llama.cpp/releases/download/{tag}/{ZipName(tag, cpu)}";

    // 디스크에서 첫 로드는 느릴 수 있어 넉넉하게 잡는다
    private const int HealthTimeoutSeconds = 180;

    private static readonly object Sync = new();
    private static readonly HttpClient HealthHttp = new() { Timeout = TimeSpan.FromSeconds(2) };
    // GitHub API는 User-Agent가 없으면 403을 반환한다.
    // 릴리스 목록(per_page=30)은 압축 없이 약 2MB라 gzip을 켠다 (약 200KB). 시간 제한도 그에 맞춰 넉넉히 둔다.
    private static readonly HttpClient ApiHttp = new(new HttpClientHandler
    {
        AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
    })
    {
        Timeout = TimeSpan.FromSeconds(30),
        DefaultRequestHeaders = { { "User-Agent", "DeepTranslation" } },
    };

    private static Process? _proc;
    private static StreamWriter? _log;
    private static string _modelId = "";
    private static int _ctxSize;
    private static string _baseUrl = "";
    private static Timer? _idleTimer;
    private static int _idleMinutes = 5;
    private static long _lastActivityTick;
    private static int _activeRequests; // 스트리밍 중인 번역 요청 수 — 0일 때만 유휴 종료한다 (BeginRequest/EndRequest)

    // ERROR_SYSTEM_INTEGRITY_POLICY_VIOLATION — 앱 컨트롤 정책(SAC 등)이 실행 파일을 차단
    private const int ErrorSystemIntegrityPolicyViolation = 4551;

    // 언어 전환이 바로 반영되도록 저장하지 않고 쓸 때마다 UiText에서 읽는다
    private static string SacBlockedMessage => UiText.Get("engine.sac.blocked");

    private static string AppDataDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "DeepTranslation");
    private static string LlamaDir => Path.Combine(AppDataDir, "llama");
    private static string LogPath => Path.Combine(AppDataDir, "llama-server.log");
    private static string CpuMarkerPath => Path.Combine(LlamaDir, "use-cpu.txt");

    /// <summary>현재 실행 중인 엔진의 모델 Id. 실행 중이 아니면 빈 문자열.</summary>
    public static string RunningModelId
    {
        get { lock (Sync) return _proc is { HasExited: false } ? _modelId : ""; }
    }

    /// <summary>
    /// Windows 스마트 앱 컨트롤(SAC)이 켜져 있는지 여부.
    /// 켜져 있으면 무서명인 llama-server.exe 실행이 차단된다 (앱별 예외 등록 불가).
    /// </summary>
    public static bool IsSmartAppControlOn
    {
        get
        {
            // VerifiedAndReputablePolicyState: 0=꺼짐, 1=켜짐(차단), 2=평가 모드(차단 안 함)
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\CI\Policy");
                return key?.GetValue("VerifiedAndReputablePolicyState") is 1;
            }
            catch
            {
                return false; // 읽기 실패는 꺼짐으로 간주
            }
        }
    }

    /// <summary>
    /// 설정된 내장 모델로 llama-server가 떠 있도록 보장하고 baseUrl을 반환한다.
    /// 같은 모델로 이미 실행 중이면 즉시 반환. 바이너리는 최초 1회 자동 다운로드.
    /// 기동 실패 시 폴백: Vulkan(-ngl 99) → Vulkan(-ngl 0, VRAM 부족 대응) → CPU 빌드.
    /// </summary>
    public static async Task<string> EnsureRunningAsync(AppSettings settings, Action<string>? onStatus, CancellationToken ct)
    {
        var model = ResolveModel(settings);

        lock (Sync)
        {
            _idleMinutes = settings.IdleUnloadMinutes;
            if (_proc is { HasExited: false } && _modelId == model.Id && _ctxSize == settings.ContextSize)
            {
                ResetIdleTimerLocked();
                return _baseUrl;
            }
        }

        Stop(); // 다른 모델이 떠 있으면 내리고 새로 기동

        // CPU 빌드로만 성공한 적이 있으면(use-cpu.txt 마커) Vulkan 시도를 건너뛴다
        bool cpuOnly = File.Exists(CpuMarkerPath);
        var attempts = cpuOnly
            ? new[] { (Cpu: true, Ngl: 0) }
            : new[] { (Cpu: false, Ngl: 99), (Cpu: false, Ngl: 0), (Cpu: true, Ngl: 0) };

        foreach (var (cpu, ngl) in attempts)
        {
            ct.ThrowIfCancellationRequested();
            string exe = await EnsureBinaryAsync(cpu, onStatus, ct);
            if (await TryStartAsync(model, exe, ngl, settings.ContextSize, onStatus, ct))
            {
                if (cpu && !cpuOnly)
                {
                    // 다음 실행부터 바로 CPU 빌드를 쓰도록 마커를 남긴다
                    try { File.WriteAllText(CpuMarkerPath, "Vulkan 기동 실패로 CPU 빌드를 사용합니다."); } catch { }
                }
                lock (Sync) return _baseUrl;
            }
        }

        // SAC이 DLL만 차단하는 변형에서는 프로세스가 떴다가 즉사해 여기까지 온다 — 같은 안내를 앞에 붙인다
        string sacHint = IsSmartAppControlOn ? SacBlockedMessage + "\n\n" : "";
        throw new LmStudioException(UiText.Get("engine.err.start") + "\n\n" + sacHint + TailLog());
    }

    /// <summary>설정의 내장 모델을 찾고 파일이 준비됐는지 확인한다 (OllamaEngine과 공용).</summary>
    internal static ModelCatalog.ModelInfo ResolveModel(AppSettings settings)
    {
        var model = ModelCatalog.Resolve(settings) ?? throw new LmStudioException(
            settings.EmbeddedModelId == ModelCatalog.CustomId
                ? UiText.Get("engine.err.nocustom")
                : UiText.Format("engine.err.unknownmodel", settings.EmbeddedModelId));
        if (!model.IsDownloaded)
            throw new LmStudioException(model.IsCustom
                ? UiText.Format("engine.err.filemissing", model.FilePath)
                : UiText.Format("engine.err.notdownloaded", model.DisplayName));
        return model;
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

    /// <summary>
    /// 서버 프로세스가 시작된 뒤 지금까지의 최대 작업 집합(MB). 프로세스가 없거나 읽지 못하면 null.
    /// 자체 검사 --pairs의 메모리 계측용 읽기 전용 접근자다 (Ollama는 자식 프로세스까지 봐야 해서 대상이 아니다).
    /// </summary>
    public static long? PeakWorkingSetMegabytes()
    {
        lock (Sync)
        {
            try
            {
                if (_proc is not { HasExited: false } proc) return null;
                proc.Refresh(); // 속성은 캐시된 값이라 읽기 전에 갱신해야 최신 피크가 나온다
                return proc.PeakWorkingSet64 / 1048576;
            }
            catch
            {
                return null;
            }
        }
    }

    /// <summary>설정 변경 반영 — LM Studio 모드로 바뀌었거나 선택 모델이 실행 중 모델과 다르면 엔진을 내린다.</summary>
    public static void ApplySettings(AppSettings settings)
    {
        lock (Sync)
        {
            if (_proc == null) return;
            _idleMinutes = settings.IdleUnloadMinutes;
            if (settings.EngineMode != "Embedded" || ModelCatalog.Resolve(settings)?.Id != _modelId || settings.ContextSize != _ctxSize)
                StopLocked();
            else
                ResetIdleTimerLocked(); // 유휴 시간 변경 즉시 반영
        }
    }

    /// <summary>엔진 프로세스를 종료하고 메모리를 회수한다. 앱 종료·모델 전환·유휴 언로드에서 호출.</summary>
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

    private static async Task<bool> TryStartAsync(ModelCatalog.ModelInfo model, string exe, int ngl, int ctxSize,
        Action<string>? onStatus, CancellationToken ct)
    {
        int port = GetFreePort();
        // -np 1: 사용자 1명·요청 직렬화(LlmGuard) — 슬롯 하나가 컨텍스트 전체를 쓰고 같은 시스템 프롬프트 KV를 재사용한다
        // --cache-ram 0: 기본값은 지난 프롬프트를 RAM에 최대 8GB까지 쌓는다 — 상주 앱에는 낭비
        string args = $"-m \"{model.FilePath}\" --host 127.0.0.1 --port {port} " +
                      $"-ngl {ngl} --ctx-size {ctxSize} -np 1 --cache-ram 0 -a {model.Id} --no-webui";
        // qwen3.5는 thinking이 기본 켜져 컨텍스트를 소진할 때까지 생각만 한다 — 템플릿에서 꺼야 즉답한다
        // (--reasoning-budget 0만으로는 안 멈춤, llama-server는 chat-template-kwargs가 정상 동작)
        // 판별은 번역 프로필과 같은 함수·같은 이름(GGUF 파일 이름 전체)으로 한다 — 사용자 GGUF도 잡힌다.
        // 샘플링이 아니라 기동 인자라서 UseModelProfile이 false여도 적용한다 (끄면 응답이 나오지 않는다).
        if (ModelProfile.For(model.ProfileName)?.ThinkingOff == true)
            args += " --jinja --chat-template-kwargs \"{\\\"enable_thinking\\\":false}\"";

        var proc = new Process
        {
            StartInfo = new ProcessStartInfo(exe, args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                WorkingDirectory = Path.GetDirectoryName(exe)!,
            }
        };

        // stdout/stderr를 로그 파일에 기록 (기동마다 덮어쓰기)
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
            // SAC 차단이면 폴백(CPU 빌드)도 같은 무서명이라 소용없다 — 전용 안내로 즉시 실패
            if (ex is Win32Exception { NativeErrorCode: ErrorSystemIntegrityPolicyViolation } || IsSmartAppControlOn)
                throw new LmStudioException(SacBlockedMessage, ex);
            throw new LmStudioException(UiText.Format("engine.err.llama.launch", ex.Message), ex);
        }
        proc.BeginOutputReadLine();
        proc.BeginErrorReadLine();

        onStatus?.Invoke(UiText.Format("engine.status.loading", model.DisplayName));
        string baseUrl = $"http://127.0.0.1:{port}";
        var sw = Stopwatch.StartNew();
        try
        {
            while (sw.Elapsed.TotalSeconds < HealthTimeoutSeconds)
            {
                ct.ThrowIfCancellationRequested();
                if (proc.HasExited) break; // healthy 전에 종료 — 다음 폴백 단계로

                try
                {
                    using var resp = await HealthHttp.GetAsync($"{baseUrl}/health", ct);
                    if (resp.IsSuccessStatusCode &&
                        (await resp.Content.ReadAsStringAsync(ct)).Contains("\"ok\""))
                    {
                        lock (Sync)
                        {
                            _proc = proc;
                            _log = log;
                            _modelId = model.Id;
                            _ctxSize = ctxSize;
                            _baseUrl = baseUrl;
                            ResetIdleTimerLocked();
                        }
                        return true;
                    }
                }
                catch (HttpRequestException) { }                                       // 아직 리슨 전 — 재시도
                catch (TaskCanceledException) when (!ct.IsCancellationRequested) { }   // 요청 타임아웃 — 재시도

                await Task.Delay(250, ct);
            }
        }
        catch
        {
            KillQuiet(proc, log); // 취소 등 — 뜨다 만 프로세스를 정리하고 전파
            throw;
        }

        KillQuiet(proc, log); // 타임아웃 또는 조기 종료 — 실패
        return false;
    }

    private static void KillQuiet(Process proc, StreamWriter log)
    {
        try { if (!proc.HasExited) { proc.Kill(entireProcessTree: true); proc.WaitForExit(3000); } } catch { }
        try { proc.Dispose(); } catch { }
        lock (log) { try { log.Dispose(); } catch { } }
    }

    // ---- 바이너리 준비 ----

    private static string BinDir(bool cpu, string? tag = null) => Path.Combine(LlamaDir, tag ?? Tag, cpu ? "cpu" : "vulkan");

    /// <summary>엔진 바이너리 설치 여부 (Vulkan 빌드 기준 — CPU 폴백 빌드는 필요 시 자동 다운로드).</summary>
    public static bool IsBinaryInstalled => FindServerExe(BinDir(cpu: false)) != null;

    /// <summary>
    /// 엔진 바이너리(Vulkan 빌드, 약 33MB)를 내려받아 설치한다
    /// (설정 창의 사전 다운로드용, 이미 설치돼 있으면 즉시 반환).
    /// onProgress에는 ModelDownloader의 (받은 바이트, 전체 바이트)가 그대로 전달된다.
    /// </summary>
    public static async Task DownloadBinaryAsync(Action<long, long>? onProgress, CancellationToken ct)
    {
        if (!IsBinaryInstalled) await DownloadBuildAsync(cpu: false, onProgress, ct);
    }

    // 지정 빌드의 zip을 내려받아 무결성을 확인한 뒤 풀고 llama-server.exe 경로를 반환한다
    private static async Task<string> DownloadBuildAsync(bool cpu, Action<long, long>? onProgress, CancellationToken ct,
        string? tag = null)
    {
        tag ??= Tag;
        // 기대 해시를 먼저 확보한다 — 얻지 못하면 내려받지도 않는다 (fail closed)
        var (expectedSha256, expectedSize) = await ResolveExpectedAsync(tag, cpu, ct);

        string dir = BinDir(cpu, tag);
        Directory.CreateDirectory(dir);
        string zipPath = dir + ".zip";
        await IntegrityCheck.DownloadAsync(ZipUrl(tag, cpu), zipPath, expectedSize, onProgress,
            UiText.Get("engine.download.failed"), discardPartial: false, ct); // .part는 남겨 다음 시도에서 이어받는다

        // 압축을 풀기 전에 SHA-256을 비교한다. 어긋나면 zip을 지우고 실패시킨다.
        if (!await IntegrityCheck.VerifyAsync(zipPath, expectedSha256, ct))
            throw new IntegrityException(UiText.Get("engine.integrity.mismatch"));

        // zip 루트 구조가 릴리스마다 다를 수 있어 해제 후 exe를 탐색해 경로를 확정한다.
        // 추출은 CPU/IO 작업 — UI 스레드에서 호출돼도 창이 멎지 않게 스레드 풀에서 수행한다.
        await Task.Run(() => ZipFile.ExtractToDirectory(zipPath, dir, overwriteFiles: true), ct);
        try { File.Delete(zipPath); } catch { }

        return FindServerExe(dir)
            ?? throw new LmStudioException(UiText.Get("engine.err.llama.noexe"));
    }

    /// <summary>
    /// 내려받을 zip의 기대 SHA-256과 크기. 앱에 고정된 기본 태그는 코드 상수를, 그 밖의 태그(사용자가 업데이트한 빌드)는
    /// 릴리스 API의 자산 digest를 쓴다. 해시를 얻지 못하면 IntegrityException — 설치하지 않는다.
    /// </summary>
    private static async Task<(string Sha256, long Size)> ResolveExpectedAsync(string tag, bool cpu, CancellationToken ct)
    {
        if (PinnedAsset(tag, cpu) is { } pinned) return pinned;

        string json;
        try
        {
            json = await ApiHttp.GetStringAsync(ReleaseByTagApi(tag), ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            throw new IntegrityException(UiText.Get("engine.integrity.lookup"), ex);
        }
        var asset = IntegrityCheck.FindAssetDigest(json, ZipName(tag, cpu));
        if (asset?.Sha256 is not { } sha256)
            throw new IntegrityException(UiText.Get("engine.integrity.nodigest"));
        return (sha256, asset.Value.Size);
    }

    /// <summary>llama-server.exe 경로를 반환한다. 없으면 릴리스 zip을 최초 1회 내려받아 푼다.</summary>
    private static async Task<string> EnsureBinaryAsync(bool cpu, Action<string>? onStatus, CancellationToken ct)
    {
        string? exe = FindServerExe(BinDir(cpu));
        if (exe != null) return exe;

        onStatus?.Invoke(UiText.Get("engine.status.downloading"));
        return await DownloadBuildAsync(cpu,
            (received, _) => onStatus?.Invoke(UiText.Format("engine.status.downloading.mb", received / 1048576)), ct);
    }

    private static string? FindServerExe(string dir)
    {
        if (!Directory.Exists(dir)) return null;
        return Directory.GetFiles(dir, "llama-server.exe", SearchOption.AllDirectories).FirstOrDefault();
    }

    // ---- 엔진 업데이트 ----

    /// <summary>GPU 기동에 실패해 CPU 빌드로 고정된 상태인지 (use-cpu.txt 마커).</summary>
    public static bool IsCpuFallback => File.Exists(CpuMarkerPath);

    /// <summary>CPU 고정을 풀어 다음 기동 때 GPU(Vulkan)부터 다시 시도한다 (드라이버 업데이트 후 등).</summary>
    public static void RetryGpu()
    {
        Stop();
        try { File.Delete(CpuMarkerPath); } catch { }
    }

    internal static int TagNumber(string tag) => int.TryParse(tag.TrimStart('b'), out int n) ? n : 0;

    /// <summary>
    /// GitHub의 최근 llama.cpp 릴리스 목록에서 설치할 수 있는 가장 높은 bNNNN 빌드를 찾는다.
    /// 현재보다 새로우면 그 태그, 이미 최신이면 null. 설치 가능한 빌드를 하나도 찾지 못하면 LmStudioException
    /// (거짓으로 "최신"이라고 하지 않는다). 네트워크 오류는 호출부로 전파한다.
    /// </summary>
    public static async Task<string?> CheckUpdateAsync(CancellationToken ct)
    {
        string json = await ApiHttp.GetStringAsync(ReleasesApi, ct);
        return SelectLatestTag(json, TagNumber(Tag));
    }

    /// <summary>
    /// 릴리스 목록 JSON(배열)에서 업데이트 후보 중 가장 높은 태그를 고른다 (네트워크 없는 순수 함수).
    /// 후보 조건: draft가 아님, 태그가 bNNNN, 이 앱이 쓰는 Windows x64 Vulkan zip 자산이 있고 그 자산에 sha256 digest가 있음.
    /// prerelease 여부는 보지 않는다 (llama.cpp의 실제 빌드는 모두 prerelease).
    /// 가장 높은 후보가 현재 번호보다 크면 그 태그, 아니면 null. 후보가 없거나 JSON이 목록이 아니면 LmStudioException.
    /// </summary>
    internal static string? SelectLatestTag(string releasesJson, int currentTagNumber)
    {
        string? best = null;
        int bestNumber = 0;
        try
        {
            using var doc = JsonDocument.Parse(releasesJson);
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var release in doc.RootElement.EnumerateArray())
                {
                    if (release.ValueKind != JsonValueKind.Object) continue;
                    if (release.TryGetProperty("draft", out var draft) && draft.ValueKind == JsonValueKind.True) continue;
                    if (!release.TryGetProperty("tag_name", out var tagProp) || tagProp.ValueKind != JsonValueKind.String) continue;
                    string? tag = tagProp.GetString();
                    if (!IsBuildTag(tag)) continue; // v1.2.0처럼 빌드가 아닌 릴리스는 건너뛴다

                    // 검증할 해시가 없는 빌드는 후보가 아니다 — 설치 단계에서 해시를 확인할 수 없기 때문이다
                    var asset = IntegrityCheck.FindAssetDigest(release, ZipName(tag!, cpu: false));
                    if (asset?.Sha256 == null) continue;

                    int number = TagNumber(tag!);
                    if (number > bestNumber)
                    {
                        best = tag;
                        bestNumber = number;
                    }
                }
            }
        }
        catch (JsonException ex)
        {
            throw new LmStudioException(UiText.Get("engine.update.nocandidate"), ex);
        }

        if (best == null) throw new LmStudioException(UiText.Get("engine.update.nocandidate"));
        return bestNumber > currentTagNumber ? best : null;
    }

    /// <summary>
    /// 지정 태그의 Vulkan 빌드를 받아 설치하고 즉시 전환한다. 실행 중 엔진은 내리고, 이전 버전 폴더는 지운다.
    /// 새 버전이면 GPU가 다시 될 수 있으므로 CPU 고정도 해제한다.
    /// </summary>
    public static async Task InstallVersionAsync(string tag, Action<long, long>? onProgress, CancellationToken ct)
    {
        if (!IsBuildTag(tag)) throw new ArgumentException("Invalid llama.cpp build tag.", nameof(tag)); // 폴더 경로·URL에 쓰이므로 형식을 강제한다
        await DownloadBuildAsync(cpu: false, onProgress, ct, tag);
        Stop();
        App.Settings.LlamaVersion = tag == DefaultTag ? "" : tag;
        App.Settings.Save();
        try { File.Delete(CpuMarkerPath); } catch { }
        foreach (var dir in Directory.GetDirectories(LlamaDir))
            if (!string.Equals(Path.GetFileName(dir), tag, StringComparison.OrdinalIgnoreCase))
                try { Directory.Delete(dir, recursive: true); } catch { } // 정리 실패는 디스크만 덜 회수된다
    }

    /// <summary>앱 기본 버전으로 되돌린다. 기본 빌드가 없으면 다음 번역 때(또는 설정 창에서) 다시 받는다.</summary>
    public static void ResetToDefaultVersion()
    {
        Stop();
        App.Settings.LlamaVersion = "";
        App.Settings.Save();
    }

    // ---- 유틸 ----

    private static int GetFreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        listener.Stop();
        return port;
    }

    // 유휴 타이머 리셋. 경과 시 프로세스를 내려 메모리를 회수한다.
    // (kill 후에도 모델 파일이 OS 페이지 캐시에 남아 재기동은 보통 1~2초로 빠르다.)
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
            if (!ShouldUnloadIdle(_proc != null, _activeRequests, _idleMinutes, Environment.TickCount64, _lastActivityTick)) return;
            StopLocked();
        }
    }

    /// <summary>
    /// 유휴 타이머 콜백이 서버를 내려도 되는지 판단한다 (순수 함수, OllamaEngine과 공용).
    /// 내릴 프로세스가 있고, 진행 중인 요청이 없고, 유휴 종료가 켜져 있으며(0분 = 안 내림), 마지막 활동 뒤 설정 시간이 지났을 때만 true.
    /// 리셋 직후 도착한 낡은 콜백(새 타이머가 이미 걸려 있음)은 경과 시간이 모자라 false가 된다.
    /// </summary>
    internal static bool ShouldUnloadIdle(bool hasProcess, int activeRequests, int idleMinutes, long nowTick, long lastActivityTick) =>
        hasProcess && activeRequests == 0 && idleMinutes > 0 && nowTick - lastActivityTick >= (long)idleMinutes * 60000 - 500;

    // 기동 실패 원인 표시용 — 로그 파일 마지막 몇 줄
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

/// <summary>
/// BeginRequest가 돌려주는 표지 (EmbeddedEngine·OllamaEngine 공용). Dispose는 한 번만 효과가 있다 —
/// 이중 해제로 진행 중 요청 수가 어긋나지 않게 한다.
/// </summary>
internal sealed class EngineRequestScope : IDisposable
{
    private Action? _onEnd;

    public EngineRequestScope(Action onEnd) => _onEnd = onEnd;

    public void Dispose() => Interlocked.Exchange(ref _onEnd, null)?.Invoke();
}
