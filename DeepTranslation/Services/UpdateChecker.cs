using System.IO;
using System.Net.Http;
using System.Reflection;
using System.Text.Json;
using System.Windows;

namespace DeepTranslation.Services;

/// <summary>GitHub Releases에서 새 버전을 확인한다.</summary>
public static class UpdateChecker
{
    /// <param name="InstallerName">설치 파일 자산 이름 — SHA256SUMS.txt에서 이 이름으로 해시를 찾는다.</param>
    /// <param name="SumsUrl">같은 릴리스의 SHA256SUMS.txt 주소. 릴리스에 없으면 빈 문자열.</param>
    public record UpdateInfo(Version Version, string InstallerUrl, long InstallerSize,
        string InstallerName = "", string SumsUrl = "");

    private const string LatestReleaseUrl =
        "https://api.github.com/repos/Kyounghun384929/deep-translation/releases/latest";

    /// <summary>수동으로 받을 때 안내하는 릴리스 페이지.</summary>
    internal const string ReleasesPageUrl = "https://github.com/Kyounghun384929/deep-translation/releases/latest";

    /// <summary>release.yml이 설치 파일과 함께 올리는 해시 목록 파일 이름 (워크플로와 반드시 같아야 한다).</summary>
    internal const string SumsAssetName = "SHA256SUMS.txt";

    // SHA256SUMS.txt는 몇백 바이트다 — 이보다 크면 잘못된 응답으로 보고 실패시킨다
    private const long MaxSumsBytes = 1 << 20;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(8) };

    static UpdateChecker()
    {
        // GitHub API는 User-Agent 헤더가 없으면 403을 반환한다
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("DeepTranslation");
        Http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
    }

    /// <summary>현재 실행 파일 버전 (Major.Minor.Build로 정규화).</summary>
    internal static Version CurrentVersion
    {
        get
        {
            var v = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0, 0);
            return new Version(v.Major, v.Minor, Math.Max(0, v.Build));
        }
    }

    /// <summary>릴리스 버전이 현재 실행 버전보다 높은지 비교한다 (Revision 자릿수 차이 무시).</summary>
    internal static bool IsNewer(Version latest) =>
        new Version(latest.Major, latest.Minor, Math.Max(0, latest.Build)) > CurrentVersion;

    /// <summary>
    /// 최신 릴리스를 확인해 새 버전이면 정보를 반환하고, 아니면 null.
    /// 네트워크 오류·파싱 실패(저장소 접근 불가 포함) 시 자동 확인(manual=false)은 완전히 조용히 넘어가고,
    /// 수동 확인(manual=true)일 때만 사용자에게 결과를 알린다.
    /// </summary>
    public static async Task<UpdateInfo?> CheckAsync(bool manual, CancellationToken ct)
    {
        UpdateInfo? latest;
        try
        {
            string json = await Http.GetStringAsync(LatestReleaseUrl, ct);
            latest = ParseLatest(json);
        }
        catch
        {
            latest = null;
        }

        if (latest == null)
        {
            if (manual)
                MessageBox.Show(UiText.Get("update.check.failed"),
                    "Deep Translation", MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }

        if (!IsNewer(latest.Version))
        {
            if (manual)
                MessageBox.Show(UiText.Format("update.latest", CurrentVersion),
                    "Deep Translation", MessageBoxButton.OK, MessageBoxImage.Information);
            return null;
        }

        return latest;
    }

    /// <summary>
    /// 릴리스 JSON에서 버전(tag_name), 설치 프로그램 자산의 이름·url·크기, SHA256SUMS.txt 주소를 추출한다. 실패 시 null.
    /// 해시 파일이 릴리스에 없어도 업데이트 정보는 반환한다 — 설치 시점(DownloadVerifiedInstallerAsync)에 실패 처리한다.
    /// </summary>
    internal static UpdateInfo? ParseLatest(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            string tag = doc.RootElement.GetProperty("tag_name").GetString() ?? "";
            if (!Version.TryParse(tag.TrimStart('v', 'V'), out var version)) return null;

            string installerName = "", installerUrl = "", sumsUrl = "";
            long installerSize = 0;
            foreach (var asset in doc.RootElement.GetProperty("assets").EnumerateArray())
            {
                string name = asset.GetProperty("name").GetString() ?? "";
                if (string.Equals(name, SumsAssetName, StringComparison.OrdinalIgnoreCase))
                {
                    if (sumsUrl.Length == 0) sumsUrl = asset.GetProperty("browser_download_url").GetString() ?? "";
                    continue;
                }
                if (installerUrl.Length > 0 ||
                    !name.StartsWith("DeepTranslation-Setup-", StringComparison.OrdinalIgnoreCase) ||
                    !name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                    continue;
                string url = asset.GetProperty("browser_download_url").GetString() ?? "";
                if (url.Length == 0) continue;
                installerName = name;
                installerUrl = url;
                installerSize = asset.TryGetProperty("size", out var s) ? s.GetInt64() : 0;
            }
            if (installerUrl.Length > 0)
                return new UpdateInfo(version, installerUrl, installerSize, installerName, sumsUrl);
        }
        catch
        {
            // 형식이 다른 응답은 업데이트 없음으로 취급
        }
        return null;
    }

    /// <summary>
    /// 설치 파일을 임시 폴더에 내려받고 같은 릴리스의 SHA256SUMS.txt와 SHA-256을 비교한다.
    /// 일치할 때만 파일 경로를 반환한다. 해시 파일 없음·항목 없음·불일치 중 하나면 내려받은 파일을 지우고
    /// IntegrityException을 던진다 — 호출부는 반환된 경로만 실행해야 한다 (fail closed).
    /// 메시지에 릴리스 페이지 주소가 들어 있어 사용자가 직접 받을 수 있다.
    /// </summary>
    public static async Task<string> DownloadVerifiedInstallerAsync(UpdateInfo info,
        Action<long, long>? onProgress, CancellationToken ct)
    {
        if (info.SumsUrl.Length == 0 || info.InstallerName.Length == 0)
            throw new IntegrityException(UiText.Format("update.integrity.unavailable", ReleasesPageUrl));

        string? expected;
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, info.SumsUrl);
            req.Headers.Accept.ParseAdd("*/*"); // 기본 Accept(vnd.github+json)는 API용 — 파일 다운로드에는 쓰지 않는다
            // 본문을 읽는 동안에도 시간 제한이 걸리도록 별도 타이머를 둔다 (HeadersRead에서는 HttpClient.Timeout이 헤더까지만 덮는다)
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
            cts.CancelAfter(TimeSpan.FromSeconds(15));
            using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, cts.Token);
            resp.EnsureSuccessStatusCode();
            // 1 MiB를 넘으면 HttpRequestException — Content-Length가 없거나 거짓이어도 버퍼링 단계에서 막힌다.
            // LoadIntoBufferAsync는 취소 토큰을 받지 않아 WaitAsync로 시간 제한을 건다 (초과하면 using이 응답을 닫아 읽기를 끊는다)
            await resp.Content.LoadIntoBufferAsync(MaxSumsBytes).WaitAsync(cts.Token);
            expected = IntegrityCheck.FindSha256(await resp.Content.ReadAsStringAsync(cts.Token), info.InstallerName);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            throw new IntegrityException(UiText.Format("update.integrity.unavailable", ReleasesPageUrl), ex);
        }
        if (expected == null)
            throw new IntegrityException(UiText.Format("update.integrity.unavailable", ReleasesPageUrl));

        string dest = Path.Combine(Path.GetTempPath(), $"DeepTranslation-Setup-{info.Version}.exe");
        // 지난 시도의 파일·이어받기 조각(.part)이 남아 있어도 검증 대상은 이번에 처음부터 받은 파일뿐이다
        try { File.Delete(dest); } catch { }
        try { File.Delete(dest + ".part"); } catch { }
        // 실패하면 dest와 dest.part를 모두 지운다 — 검증 전 조각이 다음 시도에 이어붙지 않게 한다
        await IntegrityCheck.DownloadAsync(info.InstallerUrl, dest, info.InstallerSize, onProgress,
            UiText.Format("update.download.failed", ReleasesPageUrl), discardPartial: true, ct);

        if (!await IntegrityCheck.VerifyAsync(dest, expected, ct))
            throw new IntegrityException(UiText.Format("update.integrity.mismatch", ReleasesPageUrl));
        return dest;
    }
}
