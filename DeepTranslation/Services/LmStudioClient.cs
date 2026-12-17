using System.IO;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace DeepTranslation.Services;

public class LmStudioException : Exception
{
    /// <summary>내장 모델이 다운로드되지 않았거나 지정된 GGUF 파일이 없어서 실패했는지 여부.</summary>
    public bool IsMissingModel { get; }

    /// <summary>모델이 빈 번역 결과를 반환해 실패했는지 여부.</summary>
    public bool IsEmptyOutput { get; init; }

    public LmStudioException(string message, bool isMissingModel = false) : base(message) =>
        IsMissingModel = isMissingModel;

    public LmStudioException(string message, Exception inner) : base(message, inner) { }
}

/// <summary>
/// 번역 응답이 어떻게 끝났는지. Complete가 아니면 번역문은 보여 주되 "불완전한 결과"로 표시하고 응답 캐시에는 저장하지 않는다.
/// 판정 규칙은 StreamOutcome.Classify 한 곳에 있다.
/// </summary>
public enum TranslationEnd
{
    /// <summary>정상 종료 신호(length 외의 finish_reason 또는 [DONE])를 받았다.</summary>
    Complete,
    /// <summary>출력 길이 한도에 닿아 잘렸다 (finish_reason == "length").</summary>
    TruncatedByLimit,
    /// <summary>정상 종료 신호 없이 스트림이 끝났다 (연결 끊김·서버 종료 등).</summary>
    Interrupted,
}

/// <summary>
/// 스트림이 끝난 방식. BadChunks(파싱하지 못한 청크 수)와 ReadError(본문을 받은 뒤 읽기 중 난 연결 오류)는
/// 로그·자체 검사용이며, 정상 종료 신호가 있으면 사용자에게 경고하지 않는다.
/// </summary>
public sealed record StreamOutcome(string? FinishReason, bool DoneReceived, int BadChunks, Exception? ReadError = null)
{
    public TranslationEnd End => Classify(FinishReason, DoneReceived);

    public bool ReadFailed => ReadError != null;

    /// <summary>
    /// 종료 신호 조합 → 판정 (순수 함수). "length"는 [DONE]이 뒤따라도 잘림이다(llama-server가 그렇게 보낸다).
    /// length 외의 finish_reason(stop 등)이나 [DONE]만 있으면 정상이고, 둘 다 없으면 끊김이다.
    /// </summary>
    public static TranslationEnd Classify(string? finishReason, bool doneReceived) =>
        finishReason == "length" ? TranslationEnd.TruncatedByLimit
        : !string.IsNullOrEmpty(finishReason) || doneReceived ? TranslationEnd.Complete
        : TranslationEnd.Interrupted;
}

/// <summary>OpenAI 호환 서버(LM Studio·Ollama·llama-server·vLLM 등)와 통신하는 클라이언트.</summary>
public sealed class LmStudioClient
{
    private static readonly HttpClient Http = new() { Timeout = System.Threading.Timeout.InfiniteTimeSpan };

    // 모델 목록 캐시 (키: 정규화된 서버 URL). 자동 모드의 매 번역마다 게이트 안에서 재조회되는 비용을 줄인다.
    private static readonly object ModelsCacheSync = new();
    private static readonly Dictionary<string, (List<string> Models, long Tick)> ModelsCache = new();
    private static readonly TimeSpan ModelsCacheTtl = TimeSpan.FromSeconds(30);

    public static string NormalizeBaseUrl(string? url)
    {
        url = (url ?? "").Trim();
        if (url.Length == 0) url = "http://localhost:1234";
        if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
            !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            url = "http://" + url;
        url = url.TrimEnd('/');
        // LM Studio 등은 "…/v1"을 기본 주소로 안내한다 — 요청 경로에 /v1을 직접 붙이므로 중복을 없앤다
        if (url.EndsWith("/v1", StringComparison.OrdinalIgnoreCase)) url = url[..^3];
        return url;
    }

    /// <summary>
    /// 사용 가능한 채팅 모델 목록. LM Studio 전용 엔드포인트(/api/v0/models)로 로드 상태를
    /// 확인해 이미 로드된 모델을 앞에 두고, 실패하면 표준 /v1/models로 대체한다.
    /// 30초 TTL 캐시로 자동 모드의 반복 조회를 줄인다. bypassCache=true면 캐시를 무시하고 새로 조회한다
    /// (연결 테스트·새로고침처럼 최신 상태가 필요할 때).
    /// </summary>
    public async Task<List<string>> GetModelsAsync(string baseUrl, CancellationToken ct, bool bypassCache = false, string? apiKey = null)
    {
        string root = NormalizeBaseUrl(baseUrl);

        if (!bypassCache)
        {
            lock (ModelsCacheSync)
            {
                if (ModelsCache.TryGetValue(root, out var cached) &&
                    Environment.TickCount64 - cached.Tick <= ModelsCacheTtl.TotalMilliseconds)
                    return new List<string>(cached.Models); // 호출부가 목록을 변형(재정렬)하므로 사본 반환
            }
        }

        var result = await FetchModelsAsync(root, apiKey, ct);

        lock (ModelsCacheSync)
        {
            ModelsCache[root] = (new List<string>(result), Environment.TickCount64);
        }
        return result;
    }

    /// <summary>
    /// 30초 캐시에 목록이 있을 때만 사본을 돌려준다 (네트워크 호출 없음). 없거나 만료됐으면 null.
    /// 응답 캐시 조회 전에 "지금 답할 모델"을 지연 없이 알아보는 데 쓴다.
    /// </summary>
    public List<string>? TryGetCachedModels(string baseUrl)
    {
        string root = NormalizeBaseUrl(baseUrl);
        lock (ModelsCacheSync)
        {
            return ModelsCache.TryGetValue(root, out var cached) &&
                   Environment.TickCount64 - cached.Tick <= ModelsCacheTtl.TotalMilliseconds
                ? new List<string>(cached.Models)
                : null;
        }
    }

    private async Task<List<string>> FetchModelsAsync(string root, string? apiKey, CancellationToken ct)
    {
        try
        {
            var list = await GetModelsV0Async(root, apiKey, ct);
            if (list.Count > 0) return list;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch
        {
            // 구버전 LM Studio에는 /api/v0/models가 없음 — 아래 표준 엔드포인트로 대체
        }

        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        string json;
        try
        {
            json = await GetStringAsync($"{root}/v1/models", apiKey, cts.Token);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new LmStudioException(ConnectionHelp(root), ex);
        }

        var result = new List<string>();
        if (JsonNode.Parse(json)?["data"] is JsonArray data)
        {
            foreach (var item in data)
            {
                var id = item?["id"]?.GetValue<string>();
                if (!string.IsNullOrWhiteSpace(id) && !id.Contains("embed", StringComparison.OrdinalIgnoreCase))
                    result.Add(id);
            }
        }
        return result;
    }

    private static async Task<List<string>> GetModelsV0Async(string root, string? apiKey, CancellationToken ct)
    {
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(TimeSpan.FromSeconds(5));
        string json = await GetStringAsync($"{root}/api/v0/models", apiKey, cts.Token);

        var loaded = new List<string>();
        var others = new List<string>();
        if (JsonNode.Parse(json)?["data"] is JsonArray data)
        {
            foreach (var item in data)
            {
                var id = item?["id"]?.GetValue<string>();
                var type = item?["type"]?.GetValue<string>() ?? "";
                var state = item?["state"]?.GetValue<string>() ?? "";
                if (string.IsNullOrWhiteSpace(id)) continue;
                if (type is not ("llm" or "vlm")) continue; // 임베딩 모델 제외
                if (state == "loaded") loaded.Add(id); else others.Add(id);
            }
        }
        loaded.AddRange(others);
        return loaded;
    }

    // HttpClient.GetStringAsync는 요청별 헤더를 못 붙이므로 직접 요청을 만든다
    private static async Task<string> GetStringAsync(string url, string? apiKey, CancellationToken ct)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, url);
        AddApiKey(req, apiKey);
        using var resp = await Http.SendAsync(req, ct);
        if (resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            throw new LmStudioException(UiText.Format("err.server_auth", (int)resp.StatusCode));
        resp.EnsureSuccessStatusCode();
        return await resp.Content.ReadAsStringAsync(ct);
    }

    private static void AddApiKey(HttpRequestMessage req, string? apiKey)
    {
        if (!string.IsNullOrWhiteSpace(apiKey))
            req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + apiKey.Trim());
    }

    /// <summary>스트리밍 채팅 완성 요청. 토큰이 도착할 때마다 onDelta를 호출하고, 스트림이 끝난 방식을 돌려준다.</summary>
    public async Task<StreamOutcome> StreamChatAsync(string baseUrl, string model, string systemPrompt, string userText,
        ModelProfile sampling, Action<string> onDelta, CancellationToken ct, string? apiKey = null, int? maxTokens = null)
    {
        string root = NormalizeBaseUrl(baseUrl);
        var messages = new JsonArray();
        if (systemPrompt.Length > 0) messages.Add(new JsonObject { ["role"] = "system", ["content"] = systemPrompt });
        messages.Add(new JsonObject { ["role"] = "user", ["content"] = userText });
        var payload = new JsonObject
        {
            ["model"] = model,
            ["messages"] = messages,
            ["temperature"] = sampling.Temperature,
            ["stream"] = true
        };
        // llama.cpp 이름(top_k·min_p·repeat_penalty)은 llama-server·LM Studio가 받는다. 모르는 서버는 보통 무시한다
        if (sampling.TopP is { } topP) payload["top_p"] = topP;
        if (sampling.TopK is { } topK) payload["top_k"] = topK;
        if (sampling.MinP is { } minP) payload["min_p"] = minP;
        if (sampling.RepeatPenalty is { } repeat) payload["repeat_penalty"] = repeat;
        if (maxTokens is { } max) payload["max_tokens"] = max;

        using var req = new HttpRequestMessage(HttpMethod.Post, $"{root}/v1/chat/completions")
        {
            Content = new StringContent(payload.ToJsonString(), Encoding.UTF8, "application/json")
        };
        AddApiKey(req, apiKey);

        HttpResponseMessage resp;
        try
        {
            resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        }
        catch (HttpRequestException ex)
        {
            throw new LmStudioException(ConnectionHelp(root), ex);
        }

        using (resp)
        {
            if (!resp.IsSuccessStatusCode)
            {
                string body = "";
                try { body = await resp.Content.ReadAsStringAsync(ct); } catch { }
                string hint = resp.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden
                    ? UiText.Get("err.server_apikey_hint") : "";
                throw new LmStudioException(UiText.Format("err.server_http", (int)resp.StatusCode, hint, ExtractErrorMessage(body)));
            }

            await using var stream = await resp.Content.ReadAsStreamAsync(ct);
            using var reader = new StreamReader(stream);
            return await ReadStreamAsync(reader, onDelta, ct);
        }
    }

    /// <summary>
    /// SSE 본문을 줄 단위로 읽어 delta.content를 onDelta로 넘기고 종료 방식을 돌려준다 (네트워크 없이 시험할 수 있게 분리).
    /// 서버가 보낸 오류 JSON은 LmStudioException으로 던진다. 파싱하지 못한 청크는 세어 두고 건너뛴다.
    /// 본문을 한 번 이상 받은 뒤 연결이 끊겨 읽기 오류(IOException)가 나면 예외 대신 "종료 신호 없음"으로 끝내고 오류는 ReadError에 담는다
    /// (받은 번역문을 잃지 않고 "끊겼을 수 있음"으로 표시하기 위함). 본문이 없으면 예외 그대로 전파한다.
    /// </summary>
    internal static async Task<StreamOutcome> ReadStreamAsync(TextReader reader, Action<string> onDelta, CancellationToken ct)
    {
        string? finishReason = null;
        bool done = false, gotContent = false;
        int badChunks = 0;
        try
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var line = await reader.ReadLineAsync(ct);
                if (line == null) break;
                if (!line.StartsWith("data:", StringComparison.Ordinal)) continue;
                var data = line[5..].Trim();
                if (data.Length == 0) continue;
                if (data == "[DONE]") { done = true; break; }

                JsonNode? node;
                try { node = JsonNode.Parse(data); }
                catch (JsonException) { badChunks++; continue; } // 잘린 청크는 건너뛰되 센다
                if (node is not JsonObject obj) { badChunks++; continue; }

                if (obj["error"] is { } err)
                {
                    string msg = AsString(err) ?? AsString(err["message"]) ?? err.ToJsonString();
                    throw new LmStudioException(UiText.Format("err.server_msg", msg));
                }

                if (obj["choices"] is JsonArray { Count: > 0 } choices && choices[0] is JsonObject choice)
                {
                    var delta = AsString((choice["delta"] as JsonObject)?["content"]);
                    if (!string.IsNullOrEmpty(delta))
                    {
                        gotContent = true;
                        onDelta(delta);
                    }
                    // 종료 사유는 마지막 청크에 온다 (null이거나 문자열이 아니면 없는 것으로 본다)
                    var reason = AsString(choice["finish_reason"]);
                    if (!string.IsNullOrEmpty(reason)) finishReason = reason;
                }
            }
        }
        catch (IOException ex) when (!ct.IsCancellationRequested && gotContent)
        {
            return new StreamOutcome(finishReason, done, badChunks, ReadError: ex);
        }
        return new StreamOutcome(finishReason, done, badChunks);
    }

    // 문자열 값만 꺼낸다 (null·숫자 등 다른 형식이면 null — GetValue<string>처럼 예외를 던지지 않는다)
    private static string? AsString(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) ? s : null;

    private static string ExtractErrorMessage(string body)
    {
        if (string.IsNullOrWhiteSpace(body)) return UiText.Get("err.empty_response");
        try
        {
            var err = JsonNode.Parse(body)?["error"];
            if (err is JsonValue v && v.TryGetValue<string>(out var s)) return s;
            var msg = err?["message"]?.GetValue<string>();
            if (!string.IsNullOrWhiteSpace(msg)) return msg;
        }
        catch
        {
            // JSON이 아니면 원문 일부를 그대로 표시
        }
        return body.Length > 300 ? body[..300] : body;
    }

    private static string ConnectionHelp(string baseUrl) => UiText.Format("err.server_connect", baseUrl);
}
