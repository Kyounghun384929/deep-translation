using System.Diagnostics;
using System.Runtime.ExceptionServices;
using System.Text;
using DeepTranslation.Models;

namespace DeepTranslation.Services;

public sealed class TranslationService
{
    private readonly LmStudioClient _client = new();

    // 스트리밍 중 UI 갱신 최소 간격 — 델타마다 갱신하면 O(n²)이라 긴 글에서 UI 부하가 크다.
    private const int UiEmitIntervalMs = 66;

    public sealed record Result(string Model, string TargetDisplay, string Text, bool FromCache = false,
        StreamOutcome? Outcome = null, string? IncompleteKey = null)
    {
        /// <summary>응답이 끝난 방식. Complete가 아니면 불완전한 결과다 (응답 캐시에 저장되지 않는다). 캐시에서 온 결과는 항상 Complete.</summary>
        public TranslationEnd End => Outcome?.End ?? TranslationEnd.Complete;
    }

    /// <summary>번역을 처리한 서버의 종류. 불완전한 결과에서 사용자가 할 수 있는 조치가 서버마다 달라 안내 문구를 가르는 데 쓴다.</summary>
    internal enum ServerKind
    {
        /// <summary>LM Studio 등 사용자가 따로 띄운 서버 (앱은 출력 상한을 보내지 않는다).</summary>
        External,
        /// <summary>내장 llama.cpp (설정에서 컨텍스트 길이를 바꿀 수 있다).</summary>
        LlamaCpp,
        /// <summary>내장 Ollama (컨텍스트 길이 설정이 숨겨져 있다).</summary>
        Ollama,
    }

    // LanguageMaps.MaxSourceTokens가 가정하는 시스템 프롬프트 크기(약 500토큰)와 같은 값.
    // 그 파일의 상수가 아니라 식 안의 숫자라 여기에 같은 값을 둔다 (바꾸면 둘을 함께 맞출 것).
    private const int PromptOverheadTokens = 500;

    /// <summary>
    /// 스트리밍 번역. onText에는 지금까지 누적된 표시용 번역 전체가 전달된다.
    /// LlmGuard를 통해 실행되어 동시 호출이 직렬화되고, 동일 요청은 캐시로 즉시 응답한다.
    /// 모델이 지정되지 않았으면 서버의 모델을 순서대로 시도한다(로드 실패 대비).
    /// onRawDelta는 필터를 거치기 전 델타를 그대로 받는 선택 콜백이다 (자체 검사의 시간 계측용 — 평소에는 null).
    /// </summary>
    public async Task<Result> TranslateAsync(AppSettings settings, string text, Action<string> onText,
        CancellationToken ct, bool bypassCache = false, Action<string>? onStatus = null, Action<string>? onRawDelta = null)
    {
        bool embedded = settings.EngineMode == "Embedded";
        // 내장 모드에서 실제 사용할 백엔드(Ollama/llama.cpp) — 결과가 섞이지 않게 캐시·기동에 함께 쓴다
        bool useOllama = embedded && OllamaEngine.UseOllamaBackend;
        var (targetDisplay, targetEnglish) = LanguageMaps.ResolveTarget(settings, text);
        // 폴백 언어: 대상이 한국어이면 설정된 한국어-원문 대상, 아니면 한국어.
        string fallbackEnglish = targetEnglish == "Korean"
            ? LanguageMaps.ToEnglish(settings.KoreanSourceTarget)
            : "Korean";
        // 한국어 원문은 ResolveTarget이 대상을 확정했으므로 모델에 "이미 대상 언어면 폴백" 예외 규칙을 주지 않는다
        bool allowFallback = !LanguageMaps.IsMostlyKorean(text);
        // 내장 모델 식별자 — 사용자 GGUF는 경로별로 Id가 달라 캐시·엔진 기동이 섞이지 않는다
        var embeddedModel = embedded ? ModelCatalog.Resolve(settings) : null;
        string embeddedId = embeddedModel?.Id ?? settings.EmbeddedModelId;
        // 외부 서버에서 모델 칸이 비어 있으면(자동) 서버 목록의 첫 후보가 답한다
        bool autoModel = !embedded && string.IsNullOrWhiteSpace(settings.Model);

        // 응답 캐시 키. 모델은 "지금 요청을 받을 모델"이어야 한다 — 다른 모델이 만든 결과가 돌아오면 안 된다.
        // 내장 모드는 서버 URL·LM Studio 모델명이 무관하므로 엔진 식별자로 만든다
        // (백엔드도 반영 — 같은 GGUF라도 llama.cpp와 Ollama 결과를 분리한다)
        string KeyFor(string serverModel) => LlmGuard.MakeKey(
            embedded ? (useOllama ? "embedded-ollama" : "embedded-llamacpp") : settings.ServerUrl,
            embedded ? embeddedId : serverModel,
            targetEnglish, fallbackEnglish, settings.Glossary, settings.Temperature, text);

        Result CachedResult(LlmGuard.CachedTranslation c)
        {
            onText(c.Text);
            return new Result(c.Model, ResolveDisplay(c.Language, targetDisplay, allowFallback ? fallbackEnglish : null), c.Text, FromCache: true);
        }

        // 자동 모델은 답할 모델이 서버 목록으로 정해진다. 목록이 30초 캐시에 있을 때만 그 모델로 미리 조회하고
        // (네트워크 호출이 없어 서버가 응답하지 않아도 지연이 늘지 않는다), 없으면 게이트 안에서 목록을 받은 뒤 조회한다.
        string? keyModel = ResolveKeyModel(embedded, settings.Model,
            autoModel ? _client.TryGetCachedModels(settings.ServerUrl) : null, settings.LastWorkingModel);
        string? cacheKey = keyModel == null ? null : KeyFor(keyModel);

        if (!bypassCache && cacheKey != null && LlmGuard.TryGet(cacheKey, out var cached))
            return CachedResult(cached);

        return await LlmGuard.RunExclusiveAsync(async () =>
        {
            // 게이트를 기다리는 동안 동일 요청이 먼저 완료되었을 수 있다 — 이중 확인
            if (!bypassCache && cacheKey != null && LlmGuard.TryGet(cacheKey, out var completed))
                return CachedResult(completed);

            string serverUrl = settings.ServerUrl;
            // 내장 엔진은 인증이 없으므로 사용자 API 키를 로컬 엔진에 보내지 않는다
            string? apiKey = embedded ? null : settings.ApiKey;
            List<string> candidates;
            if (embedded)
            {
                // 엔진을 기동하기 전에 모델 파일 존재 여부를 먼저 확인한다 (엔진 시작 실패와 정확히 구별)
                if (embeddedModel == null || !embeddedModel.IsDownloaded)
                {
                    string msg = settings.EmbeddedModelId == ModelCatalog.CustomId
                        ? (embeddedModel == null
                            ? UiText.Get("err.custom_model_unset")
                            : UiText.Format("err.custom_model_missing", embeddedModel.FilePath))
                        : (embeddedModel == null
                            ? UiText.Format("err.unknown_model", settings.EmbeddedModelId)
                            : UiText.Format("err.model_not_downloaded", embeddedModel.DisplayName));
                    throw new LmStudioException(msg, isMissingModel: true);
                }

                // 내장 엔진: 필요 시 서버를 기동하고 후보 모델 하나만 시도한다
                if (useOllama)
                {
                    // Ollama는 "dt-"를 붙인 모델명으로 기존 GGUF를 재활용해 등록·기동한다
                    serverUrl = await OllamaEngine.EnsureRunningAsync(settings, onStatus, ct);
                    candidates = new List<string> { OllamaEngine.OllamaModelName(embeddedId) };
                }
                else
                {
                    serverUrl = await EmbeddedEngine.EnsureRunningAsync(settings, onStatus, ct);
                    candidates = new List<string> { embeddedId };
                }
                onStatus?.Invoke(UiText.Get("popup.status.translating")); // 로딩 상태 표시를 되돌린다
            }
            else if (!string.IsNullOrWhiteSpace(settings.Model))
            {
                candidates = new List<string> { settings.Model };
            }
            else
            {
                List<string> models;
                try
                {
                    models = await _client.GetModelsAsync(settings.ServerUrl, ct, apiKey: settings.ApiKey);
                }
                catch (Exception) when (!ct.IsCancellationRequested)
                {
                    // 목록을 못 받았다 (서버가 꺼졌거나 목록만 실패). 답할 모델을 모르므로 일반 조회는 못 하지만,
                    // 마지막으로 성공한 모델의 키로 딱 한 번만 본다. 키에 모델이 들어 있어 그 모델이 만든 결과만 적중한다.
                    // 다시 번역(bypassCache)은 캐시를 쓰지 않는다. 적중하지 않으면 원래 오류를 그대로 던진다.
                    if (!bypassCache && !string.IsNullOrWhiteSpace(settings.LastWorkingModel)
                        && LlmGuard.TryGet(KeyFor(settings.LastWorkingModel), out var lastHit))
                        return CachedResult(lastHit);
                    throw;
                }
                if (models.Count == 0)
                    throw new LmStudioException(UiText.Get("err.server_no_models"));
                candidates = PickCandidates(models, settings.LastWorkingModel);
                // 이제 첫 후보(=이번에 답할 모델)가 정해졌다 — 그 모델의 캐시를 확인한다.
                if (!bypassCache && LlmGuard.TryGet(KeyFor(candidates[0]), out var autoHit))
                    return CachedResult(autoHit);
            }

            // 내장 엔진은 요청이 끝날 때까지 유휴 종료를 막는다 — 스트림이 유휴 시간보다 오래 걸려도 서버가 내려가지 않게 한다.
            // 성공·실패·취소 어느 경로로 나가든 using이 해제하고, 그때 유휴 타이머가 다시 걸린다.
            using var activity = embedded ? (useOllama ? OllamaEngine.BeginRequest() : EmbeddedEngine.BeginRequest()) : null;

            string systemPrompt = LanguageMaps.BuildSystemPrompt(targetEnglish, fallbackEnglish, settings.Glossary, allowFallback);
            // 내장 엔진 출력 상한: 작은 모델이 같은 문장을 반복하면 컨텍스트가 찰 때까지(수 분) 게이트를 붙잡는다.
            // 번역문은 원문 추정 토큰의 약 2.5배 이내 — 여유를 두고 4배+256으로 끊는다.
            // 사용자 GGUF·외부 서버는 thinking 모델일 수 있어(생각 토큰도 상한에 포함) 두지 않는다.
            // 잘림이 이 상한 때문인지는 IncompleteStatusKey가 가른다 (같은 값을 쓰도록 상한은 OutputCap 한 곳에서 구한다).
            int sourceTokens = LanguageMaps.EstimateTokens(text);
            int? maxTokens = embeddedModel is { IsCustom: false } ? OutputCap(sourceTokens) : null;
            LmStudioException? lastError = null;
            foreach (var model in candidates)
            {
                ct.ThrowIfCancellationRequested();
                // 모델별 샘플링·프롬프트 방식. 내장 엔진(llama.cpp·Ollama)은 GGUF 파일 이름 전체로, 외부 서버는 모델명으로 판별한다
                // (Qwen3.5 생각 끄기와 같은 이름·같은 함수). 모르는 모델이거나 settings.json의 UseModelProfile이 false면 설정 온도만 보낸다.
                var profile = (settings.UseModelProfile ? ModelProfile.For(embeddedModel?.ProfileName ?? model) : null)
                              ?? new ModelProfile(settings.Temperature);
                // Hy-MT(2에서 확인)는 시스템 프롬프트의 대상 언어 지시를 무시하고 원문 언어로 되받아쓴다(공식 문서: 기본 system_prompt 없음,
                // 지시는 사용자 턴). 영어 단어가 섞인 한국어 원문을 "이미 영어"로 보기도 하므로 공식 지시문만 사용자 턴에 보낸다.
                string userText = profile.UserTurnPrompt ? LanguageMaps.BuildHyMtPrompt(targetEnglish, settings.Glossary, text) : text;
                string sysText = profile.UserTurnPrompt ? "" : systemPrompt;
                var raw = new StringBuilder();
                var marker = new MarkerFilter();
                var sw = Stopwatch.StartNew();
                long lastEmit = -UiEmitIntervalMs; // 첫 델타는 즉시 반영되도록
                try
                {
                    var outcome = await _client.StreamChatAsync(serverUrl, model, sysText, userText,
                        profile,
                        delta =>
                        {
                            onRawDelta?.Invoke(delta);
                            raw.Append(delta);
                            // UI 갱신 스로틀: 마지막 emit 후 일정 시간이 지났을 때만 표시용 본문을 계산·전달한다.
                            long now = sw.ElapsedMilliseconds;
                            if (now - lastEmit < UiEmitIntervalMs) return;
                            lastEmit = now;
                            string body = marker.Process(ThinkFilter.Strip(raw.ToString()));
                            if (body.Length > 0) onText(body);
                        }, ct, apiKey, maxTokens);

                    string final = raw.Length > 0 ? marker.Finish(ThinkFilter.Strip(raw.ToString())).Trim() : "";
                    if (final.Length == 0)
                    {
                        // 읽기 오류로 끊겼는데 보여 줄 본문이 없다 — 예전처럼 오류를 그대로 전파한다 (다음 후보로 넘어가지 않는다)
                        if (outcome.ReadError != null) ExceptionDispatchInfo.Capture(outcome.ReadError).Throw();

                        // 응답 본문이 없거나 필터링 후 빈 문자열 — 실패로 처리하고 캐시하지 않는다
                        lastError = new LmStudioException(UiText.Format(
                            embedded ? "err.model_no_output_embedded" : "err.model_no_output_server", model))
                        { IsEmptyOutput = true };
                        continue;
                    }

                    // 성공 모델을 설정에 영속화 (LM Studio 모드에서만, 값이 바뀔 때만 저장). 도중에 끊긴 응답의 모델은 저장하지 않는다.
                    if (!embedded && ShouldRememberModel(outcome.End) && settings.LastWorkingModel != model)
                    {
                        settings.LastWorkingModel = model;
                        settings.Save();
                    }

                    onText(final);
                    string markerLang = marker.MarkerLanguage; // 파싱된 실제 번역 언어(영어명), 실패 시 ""
                    // 정상 종료한 결과만 캐시에 저장한다 — 길이 한도로 잘렸거나 도중에 끊긴 번역은 보여 주기만 한다.
                    // 키는 실제로 답한 모델로 만든다 (자동 모드에서 폴백 모델이 답했으면 그 모델의 키).
                    if (IsCacheable(outcome.End)) LlmGuard.Store(KeyFor(model), final, model, markerLang);
                    // 불완전한 결과의 안내 문구 — 프롬프트 크기 추정에는 용어집도 들어가므로 원문과 함께 센다
                    string? incompleteKey = IncompleteStatusKey(outcome.End,
                        !embedded ? ServerKind.External : useOllama ? ServerKind.Ollama : ServerKind.LlamaCpp,
                        maxTokens, sourceTokens + LanguageMaps.EstimateTokens(settings.Glossary ?? ""), settings.ContextSize);
                    return new Result(model, ResolveDisplay(markerLang, targetDisplay, allowFallback ? fallbackEnglish : null), final,
                        Outcome: outcome, IncompleteKey: incompleteKey);
                }
                catch (LmStudioException ex)
                {
                    lastError = ex; // 다음 후보 모델로 재시도
                }
            }

            throw lastError ?? new LmStudioException(UiText.Get("err.translate_failed"));
        }, ct);
    }

    /// <summary>자동 모델 후보: 마지막으로 성공한 모델을 앞에 두고 최대 3개 (순수 함수). 첫 후보가 이번에 답할 모델이다.</summary>
    internal static List<string> PickCandidates(IReadOnlyList<string> models, string lastWorkingModel)
    {
        var list = new List<string>(models);
        if (!string.IsNullOrWhiteSpace(lastWorkingModel) && list.Remove(lastWorkingModel))
            list.Insert(0, lastWorkingModel);
        return list.Take(3).ToList();
    }

    /// <summary>
    /// 응답 캐시 조회 전에 키에 넣을 "지금 답할 모델" (순수 함수). 내장 엔진은 모델 칸이 무관하므로 빈 문자열(키는 엔진 식별자로 만든다),
    /// 지정 모델이면 그 모델, 자동 모델이면 목록(30초 캐시)의 첫 후보. 목록을 모르면 null — 게이트 안에서 목록을 받은 뒤 정한다.
    /// </summary>
    internal static string? ResolveKeyModel(bool embedded, string settingsModel, IReadOnlyList<string>? knownModels, string lastWorkingModel)
    {
        if (embedded) return "";
        if (!string.IsNullOrWhiteSpace(settingsModel)) return settingsModel;
        return knownModels is { Count: > 0 } ? PickCandidates(knownModels, lastWorkingModel)[0] : null;
    }

    /// <summary>응답 캐시에 저장해도 되는 결과인지 (순수 함수). 정상 종료한 번역만 저장한다.</summary>
    internal static bool IsCacheable(TranslationEnd end) => end == TranslationEnd.Complete;

    /// <summary>
    /// 응답한 모델을 LastWorkingModel로 기억해도 되는지 (순수 함수). 정상 종료와 길이 한도로 잘린 응답은 기억한다 —
    /// 잘림은 모델이 로드되어 답을 냈다는 뜻이다. 도중에 끊긴 응답은 기억하지 않는다 — 생성 중에 죽는 모델이 첫 후보로 굳는 것을 막는다.
    /// </summary>
    internal static bool ShouldRememberModel(TranslationEnd end) => end != TranslationEnd.Interrupted;

    /// <summary>앱이 내장 카탈로그 모델에 보내는 출력 토큰 상한 (max_tokens). 요청과 잘림 원인 판정이 같은 값을 쓴다.</summary>
    internal static int OutputCap(int sourceTokens) => sourceTokens * 4 + 256;

    /// <summary>
    /// 불완전한 결과(잘림·끊김)에 띄울 안내 문구의 UiText 키 (순수 함수). 정상 종료면 null.
    /// 길이 한도로 잘렸을 때 사용자가 할 수 있는 조치는 서버마다 다르다:
    /// 외부 서버는 서버 쪽 출력 설정, Ollama는 컨텍스트 설정이 숨겨져 있어 나눠서 번역하기, llama.cpp는 컨텍스트 길이를 늘리는 것이다.
    /// 다만 내장 엔진에서 앱이 출력 상한(sentMaxTokens)을 보냈고 "프롬프트 + 상한"이 컨텍스트보다 작으면 컨텍스트가 먼저 찰 수 없다 —
    /// 상한에 닿은 것이므로(작은 모델의 반복 생성 등) 컨텍스트를 늘려도 소용이 없어 중립 문구를 쓴다.
    /// sourceTokens는 원문(과 용어집)의 LanguageMaps.EstimateTokens 값이고, 시스템 프롬프트 몫은 여기서 더한다.
    /// </summary>
    internal static string? IncompleteStatusKey(TranslationEnd end, ServerKind server, int? sentMaxTokens, int sourceTokens, int contextSize)
    {
        if (end == TranslationEnd.Complete) return null;
        if (end == TranslationEnd.Interrupted) return "popup.status.interrupted";
        if (server == ServerKind.External) return "popup.status.cut_server";
        // 앱이 상한을 보냈고 프롬프트 + 상한이 컨텍스트 안이면 상한에 닿은 것이다 (llama.cpp·Ollama 공통).
        // Ollama는 등록된 num_ctx가 설정과 다를 수 있어도 안전하다 — cut_cap 문구도 나눠서 번역하기를 함께 안내한다.
        if (sentMaxTokens is { } cap && sourceTokens + PromptOverheadTokens + cap < contextSize)
            return "popup.status.cut_cap";
        return server == ServerKind.Ollama ? "popup.status.cut_split" : "popup.status.cut_context";
    }

    // 마커에서 파싱된 언어(영어명)를 표시명으로 변환한다. 마커는 요청한 대상 또는 허용된 폴백 언어일 때만 믿고,
    // 그 외(미등록·파싱 실패·모델이 엉뚱한 마커를 붙인 경우)에는 요청 대상 표시명을 유지한다.
    private static string ResolveDisplay(string markerLanguage, string requestedDisplay, string? fallbackEnglish)
    {
        if (markerLanguage == fallbackEnglish && fallbackEnglish != null)
            return LanguageMaps.ToDisplay(fallbackEnglish) ?? requestedDisplay;
        return requestedDisplay;
    }
}
