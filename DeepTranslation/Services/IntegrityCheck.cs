using System.IO;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;

namespace DeepTranslation.Services;

/// <summary>
/// 내려받은 파일의 무결성 검증이 실패했거나 검증할 해시를 얻지 못했을 때의 예외.
/// 메시지는 사용자에게 그대로 보이므로 UiText로 만든다. LmStudioException을 상속해 번역 창에도 그대로 표시된다.
/// </summary>
public sealed class IntegrityException : LmStudioException
{
    public IntegrityException(string message) : base(message) { }
    public IntegrityException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// 내려받은 실행 파일(업데이트 설치 파일, 엔진 zip)의 SHA-256 검증 보조.
/// 해시를 얻지 못하거나 어긋나면 항상 "실행하지 않는" 쪽(fail closed)으로 처리한다.
/// </summary>
internal static class IntegrityCheck
{
    /// <summary>GitHub 릴리스 자산의 digest 값에서 해시를 꺼낸다 ("sha256:&lt;64자리 hex&gt;"). 형식이 다르면 null.</summary>
    internal static string? ParseDigest(string? digest)
    {
        const string prefix = "sha256:";
        if (digest == null || !digest.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
        string hex = digest[prefix.Length..].Trim();
        return IsSha256Hex(hex) ? hex.ToLowerInvariant() : null;
    }

    internal static bool IsSha256Hex(string s) => s.Length == 64 && s.All(Uri.IsHexDigit);

    /// <summary>두 SHA-256 hex 문자열이 같은지 비교한다 (대소문자 무시). 둘 중 하나라도 null이거나 형식이 틀리면 false.</summary>
    internal static bool HashEquals(string? expected, string? actual) =>
        expected != null && actual != null && IsSha256Hex(expected) && IsSha256Hex(actual) &&
        string.Equals(expected, actual, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// SHA256SUMS.txt(release.yml이 만드는 형식: 한 줄에 "&lt;64자리 hex&gt;  &lt;파일명&gt;", CRLF 또는 LF)에서
    /// 파일명의 SHA-256을 찾아 소문자로 반환한다. sha256sum의 "*파일명" 표기도 받는다.
    /// 항목이 없거나, 형식이 틀리거나, 같은 이름에 서로 다른 해시가 있으면 null — 호출부는 실행하지 않고 실패 처리한다.
    /// </summary>
    internal static string? FindSha256(string sumsText, string fileName)
    {
        if (fileName.Length == 0) return null;
        string? found = null;
        foreach (string raw in sumsText.TrimStart('\uFEFF').Split('\n'))
        {
            string line = raw.Trim(); // CRLF의 CR과 앞뒤 공백 제거
            if (line.Length <= 65 || line[64] != ' ') continue;
            string hash = line[..64];
            if (!IsSha256Hex(hash)) continue;

            // 구분자: 공백 1~2개 + 선택적 '*' ("해시  이름" 또는 "해시 *이름"). 그보다 많은 공백·'*'은 이름의 일부로 보아 불일치 처리한다
            string rest = line[64..];
            int pos = 0;
            while (pos < rest.Length && pos < 2 && rest[pos] == ' ') pos++;
            if (pos < rest.Length && rest[pos] == '*') pos++;
            if (!string.Equals(rest[pos..], fileName, StringComparison.Ordinal)) continue;

            hash = hash.ToLowerInvariant();
            if (found != null && found != hash) return null; // 같은 이름에 다른 해시 — 어느 쪽도 믿지 않는다
            found = hash;
        }
        return found;
    }

    /// <summary>GitHub 릴리스 API 응답에서 자산(이름 일치)의 digest 해시와 크기를 찾는다.</summary>
    /// <returns>자산이 없거나 JSON이 깨졌으면 null. 자산은 있는데 digest가 없거나 형식이 틀리면 Sha256만 null.</returns>
    internal static AssetDigest? FindAssetDigest(string releaseJson, string assetName)
    {
        try
        {
            using var doc = JsonDocument.Parse(releaseJson);
            return FindAssetDigest(doc.RootElement, assetName);
        }
        catch
        {
            // 형식이 다른 응답은 자산 없음으로 취급
            return null;
        }
    }

    /// <summary>릴리스 목록 응답의 항목처럼 이미 파싱된 릴리스 객체에서 자산의 digest 해시와 크기를 찾는다.</summary>
    internal static AssetDigest? FindAssetDigest(JsonElement release, string assetName)
    {
        try
        {
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                if (asset.GetProperty("name").GetString() != assetName) continue;
                string? digest = asset.TryGetProperty("digest", out var d) && d.ValueKind == JsonValueKind.String
                    ? d.GetString() : null;
                long size = asset.TryGetProperty("size", out var s) && s.ValueKind == JsonValueKind.Number ? s.GetInt64() : 0;
                return new AssetDigest(ParseDigest(digest), size);
            }
        }
        catch
        {
            // 형식이 다른 응답은 자산 없음으로 취급
        }
        return null;
    }

    internal readonly record struct AssetDigest(string? Sha256, long Size);

    /// <summary>
    /// ModelDownloader로 내려받되, 그 고정 한국어 문구의 IOException·HttpRequestException을
    /// 호출부가 정한 UiText 메시지의 IntegrityException으로 바꿔 던진다. 취소(OperationCanceledException)는 그대로 전파한다.
    /// discardPartial이 true이면 실패한 시도의 파일과 .part를 지운다 (false면 .part를 남겨 다음에 이어받는다).
    /// </summary>
    internal static async Task DownloadAsync(string url, string destPath, long expectedSize,
        Action<long, long>? onProgress, string failureMessage, bool discardPartial, CancellationToken ct)
    {
        try
        {
            await ModelDownloader.DownloadAsync(url, destPath, expectedSize, onProgress, ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested && ex is IOException or HttpRequestException)
        {
            if (discardPartial)
            {
                try { File.Delete(destPath); } catch { }
                try { File.Delete(destPath + ".part"); } catch { }
            }
            throw new IntegrityException(failureMessage, ex);
        }
    }

    /// <summary>
    /// 파일의 SHA-256(소문자 hex). 큰 파일(Ollama 약 1.4GB)도 스트림으로 읽는다.
    /// 읽기가 동기로 끝나는 경우(캐시된 파일)에도 호출 스레드(UI)가 멎지 않도록 스레드 풀에서 계산한다.
    /// </summary>
    internal static Task<string> ComputeSha256Async(string path, CancellationToken ct) => Task.Run(async () =>
    {
        await using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 1 << 16, useAsync: true);
        byte[] hash = await SHA256.HashDataAsync(fs, ct);
        return Convert.ToHexString(hash).ToLowerInvariant();
    }, ct);

    /// <summary>
    /// 파일이 기대 해시와 같은지 확인한다. 같으면 true.
    /// 기대 해시가 없거나 다르거나 검증 중 취소·오류가 나면 파일을 지운다 (검증하지 못한 파일은 남기지 않는다).
    /// </summary>
    internal static async Task<bool> VerifyAsync(string path, string? expectedSha256, CancellationToken ct)
    {
        bool ok = false;
        try
        {
            if (expectedSha256 != null)
                ok = HashEquals(expectedSha256, await ComputeSha256Async(path, ct));
            return ok;
        }
        finally
        {
            if (!ok)
            {
                try { File.Delete(path); } catch { } // 지우지 못해도 호출부가 실패를 던지므로 실행되지는 않는다
            }
        }
    }
}
