using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;

namespace DeepTranslation.Services;

/// <summary>
/// 대용량 파일 다운로더 (GGUF 모델, llama.cpp zip 공용).
/// ".part" 임시 파일에 받고 완료 후 최종 이름으로 바꾼다. 중단된 .part는 Range 요청으로 이어받는다.
/// </summary>
public static class ModelDownloader
{
    private static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };

    static ModelDownloader()
    {
        // GitHub 릴리스 자산 다운로드는 User-Agent가 없으면 거부될 수 있다 (HF에는 무해)
        Http.DefaultRequestHeaders.UserAgent.ParseAdd("DeepTranslation");
    }

    // 진행 콜백 호출 간격 (바이트) — 너무 잦은 UI 갱신을 막는다
    private const long ProgressStepBytes = 1024 * 1024;

    /// <summary>
    /// url을 destPath로 내려받는다. expectedSize가 양수이면 완료 후 크기를 검증하고
    /// 불일치 시 .part를 지우고 실패 처리한다. onProgress에는 (받은 바이트, 전체 바이트)가 전달된다.
    /// 취소 시 .part는 남겨 두어 다음에 이어받을 수 있게 한다.
    /// expectedSha256이 있으면 최종 이름으로 바꾸기 전에 .part의 SHA-256을 비교한다 (계산 직전에 onVerifying 호출).
    /// 해시가 다르면 .part를 지우고 IntegrityException을 던진다 — 최종 이름에는 검증을 통과한 파일만 남는다.
    /// 검증 중 취소되면 다 받은 .part를 남기고, 다음 호출은 네트워크 없이 검증부터 다시 한다.
    /// </summary>
    public static async Task DownloadAsync(string url, string destPath, long expectedSize,
        Action<long, long>? onProgress, CancellationToken ct, string? expectedSha256 = null, Action? onVerifying = null)
    {
        string partPath = destPath + ".part";
        Directory.CreateDirectory(Path.GetDirectoryName(destPath)!);
        if (string.IsNullOrEmpty(expectedSha256)) expectedSha256 = null;

        long existing = File.Exists(partPath) ? new FileInfo(partPath).Length : 0;
        if (expectedSize > 0 && existing == expectedSize && expectedSha256 != null)
        {
            // 크기가 다 찬 .part (해시 검증 중 취소된 경우) — 다시 받지 않고 검증부터 한다
            await FinishAsync(partPath, destPath, expectedSha256, onVerifying, ct);
            onProgress?.Invoke(existing, expectedSize);
            return;
        }
        if (expectedSize > 0 && existing >= expectedSize)
        {
            // 기대 크기 이상인 .part는 손상으로 보고 처음부터 다시 받는다 (검증할 해시가 없으면 다 찬 것도 믿지 않는다)
            File.Delete(partPath);
            existing = 0;
        }

        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        if (existing > 0) req.Headers.Range = new RangeHeaderValue(existing, null);

        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (resp.StatusCode == HttpStatusCode.RequestedRangeNotSatisfiable)
        {
            // 서버 기준으로 유효하지 않은 .part — 지우고 처음부터 다시
            File.Delete(partPath);
            await DownloadAsync(url, destPath, expectedSize, onProgress, ct, expectedSha256, onVerifying);
            return;
        }
        // 상태 코드를 예외에 싣는다 — 호출부가 다시 시도할 만한 실패인지(4xx면 아님) 구별한다
        if (!resp.IsSuccessStatusCode)
            throw new HttpRequestException(UiText.Format("err.download_http", (int)resp.StatusCode, url), null, resp.StatusCode);

        // Range를 요청했는데 206이 아니면 서버가 전체를 다시 보내는 것 — 처음부터 덮어쓴다
        bool resume = existing > 0 && resp.StatusCode == HttpStatusCode.PartialContent;
        long received = resume ? existing : 0;
        long total = expectedSize > 0 ? expectedSize : received + (resp.Content.Headers.ContentLength ?? 0);

        await using (var fs = new FileStream(partPath, resume ? FileMode.Append : FileMode.Create, FileAccess.Write))
        await using (var body = await resp.Content.ReadAsStreamAsync(ct))
        {
            var buffer = new byte[81920];
            long lastReport = received;
            int read;
            while ((read = await body.ReadAsync(buffer, ct)) > 0)
            {
                await fs.WriteAsync(buffer.AsMemory(0, read), ct);
                received += read;
                if (onProgress != null && received - lastReport >= ProgressStepBytes)
                {
                    lastReport = received;
                    onProgress(received, total);
                }
            }
        }

        long finalSize = new FileInfo(partPath).Length;
        if (expectedSize > 0 && finalSize != expectedSize)
        {
            File.Delete(partPath);
            throw new IOException(UiText.Format("err.download_size", finalSize, expectedSize));
        }
        await FinishAsync(partPath, destPath, expectedSha256, onVerifying, ct);
        onProgress?.Invoke(finalSize, total);
    }

    /// <summary>
    /// 다시 시도해도 같은 결과일 실패인지: 서버가 파일을 줄 수 없다고 답한 HTTP 4xx (주소가 없어졌거나 접근이 막힘).
    /// 408(시간 초과)·429(요청 과다)는 잠시 뒤 다시 하면 되는 실패라 제외한다. 네트워크 오류·5xx도 아니다.
    /// </summary>
    public static bool IsUnavailable(Exception ex) =>
        ex is HttpRequestException { StatusCode: { } code } && (int)code is >= 400 and < 500 and not 408 and not 429;

    // 해시가 주어졌으면 .part를 검증한 뒤 최종 이름으로 바꾼다. 불일치면 .part를 지우고 실패, 취소면 .part를 남긴다.
    private static async Task FinishAsync(string partPath, string destPath, string? expectedSha256,
        Action? onVerifying, CancellationToken ct)
    {
        if (expectedSha256 != null)
        {
            onVerifying?.Invoke();
            string actual = await IntegrityCheck.ComputeSha256Async(partPath, ct);
            if (!IntegrityCheck.HashEquals(expectedSha256, actual))
            {
                File.Delete(partPath);
                throw new IntegrityException(UiText.Get("download.integrity.mismatch"));
            }
        }
        File.Move(partPath, destPath, overwrite: true);
    }
}
