using System.IO;
using DeepTranslation.Windows;

namespace DeepTranslation.Services;

/// <summary>
/// 번역 경로 자체 검사 (네트워크·모델 불필요): 응답 종료 판정, 실제 서버 형태의 SSE, 잘림 안내 문구, 유휴 종료 조건, 요청 진행 상태, 자동 모델 캐시, 계측 계산.
/// 모든 줄이 실제 로직을 호출한다. 하나라도 어긋나면 false를 돌려주고, 호출한 쪽이 종료 코드를 1로 만든다.
/// </summary>
internal static class TranslationPathCheck
{
    public static async Task<bool> RunAsync(Action<string> output)
    {
        bool allOk = true;
        bool Track(bool ok) { allOk &= ok; return ok; }

        // ---- 응답 종료 판정: SSE 본문을 실제 파서(ReadStreamAsync)에 넣어 본다 ----
        static string Chunk(string content, string? finish = null) =>
            "data: {\"choices\":[{\"delta\":{\"content\":\"" + content + "\"},\"finish_reason\":" +
            (finish == null ? "null" : "\"" + finish + "\"") + "}]}\n\n";
        static string Last(string finish) => "data: {\"choices\":[{\"delta\":{},\"finish_reason\":\"" + finish + "\"}]}\n\n";
        const string DoneLine = "data: [DONE]\n\n";

        async Task<(StreamOutcome Outcome, string Text)> Read(string sse)
        {
            var text = new System.Text.StringBuilder();
            var outcome = await LmStudioClient.ReadStreamAsync(new StringReader(sse), d => text.Append(d), CancellationToken.None);
            return (outcome, text.ToString());
        }

        // length는 [DONE]이 뒤따라도 잘림이다 (llama-server가 그렇게 보낸다)
        var length = await Read(Chunk("a") + Chunk("b") + Last("length") + DoneLine);
        bool lengthOk = Track(length.Outcome.End == TranslationEnd.TruncatedByLimit && length.Text == "ab" && length.Outcome.DoneReceived);
        var stop = await Read(Chunk("a") + Chunk("b") + Last("stop") + DoneLine);
        bool stopOk = Track(stop.Outcome.End == TranslationEnd.Complete && stop.Outcome.FinishReason == "stop");
        // 구형 서버: finish_reason 없이 [DONE]만 보낸다 → 정상
        var doneOnly = await Read(Chunk("a") + DoneLine);
        bool doneOnlyOk = Track(doneOnly.Outcome.End == TranslationEnd.Complete && doneOnly.Outcome.FinishReason == null);
        // 본문 뒤에 종료 신호 없이 끝남 → 끊김
        var eof = await Read(Chunk("a") + Chunk("b"));
        bool eofOk = Track(eof.Outcome.End == TranslationEnd.Interrupted && eof.Text == "ab");
        // 깨진 청크가 섞여도 stop으로 끝나면 정상이고, 청크 수는 남는다 (사용자에게 경고하지 않는다)
        var bad = await Read(Chunk("a") + "data: {\"choices\":[{\"delta\":{\"cont\n\n" + Chunk("b") + Last("stop"));
        bool badOk = Track(bad.Outcome.End == TranslationEnd.Complete && bad.Outcome.BadChunks == 1 && bad.Text == "ab");
        // 서버가 오류 JSON을 보내면 예외 (기존과 같은 오류 처리)
        bool errorThrows;
        try { await Read(Chunk("a") + "data: {\"error\":{\"message\":\"boom\"}}\n\n"); errorThrows = false; }
        catch (LmStudioException ex) { errorThrows = ex.Message.Contains("boom"); }
        Track(errorThrows);
        // 이상한 청크: 빈 choices, 문자열이 아닌 finish_reason — 예외 없이 지나가야 한다
        var odd = await Read("data: {\"choices\":[]}\n\ndata: {\"choices\":[{\"delta\":{},\"finish_reason\":5}]}\n\n" + Chunk("a") + DoneLine);
        bool oddOk = Track(odd.Outcome.End == TranslationEnd.Complete && odd.Text == "a" && odd.Outcome.FinishReason == null);
        // 연결이 끊겨 읽기 오류가 난 경우: 본문을 받은 뒤면 끊김으로 끝내고, 받기 전이면 예외 그대로
        var cut = await LmStudioClient.ReadStreamAsync(new FailingReader(Chunk("a")), _ => { }, CancellationToken.None);
        bool ioCutOk = Track(cut.End == TranslationEnd.Interrupted && cut.ReadFailed);
        bool ioEmptyThrows;
        try { await LmStudioClient.ReadStreamAsync(new FailingReader(""), _ => { }, CancellationToken.None); ioEmptyThrows = false; }
        catch (IOException) { ioEmptyThrows = true; }
        Track(ioEmptyThrows);
        output($"stream-end: length={lengthOk} stop={stopOk} done-only={doneOnlyOk} eof={eofOk} bad-chunk={badOk}(chunks={bad.Outcome.BadChunks}) " +
               $"error-throws={errorThrows} odd-chunks={oddOk} io-cut={ioCutOk} io-before-body-throws={ioEmptyThrows} (전부 True여야 정상)");

        // 종료 신호 조합 표와 캐시 저장 조건
        bool table = Track(
            StreamOutcome.Classify("length", false) == TranslationEnd.TruncatedByLimit
            && StreamOutcome.Classify("length", true) == TranslationEnd.TruncatedByLimit
            && StreamOutcome.Classify("stop", false) == TranslationEnd.Complete
            && StreamOutcome.Classify("stop", true) == TranslationEnd.Complete
            && StreamOutcome.Classify(null, true) == TranslationEnd.Complete
            && StreamOutcome.Classify("", true) == TranslationEnd.Complete
            && StreamOutcome.Classify(null, false) == TranslationEnd.Interrupted
            && StreamOutcome.Classify("", false) == TranslationEnd.Interrupted);
        bool cacheable = Track(TranslationService.IsCacheable(TranslationEnd.Complete)
            && !TranslationService.IsCacheable(TranslationEnd.TruncatedByLimit)
            && !TranslationService.IsCacheable(TranslationEnd.Interrupted));
        output($"stream-rule: table={table} only-complete-cached={cacheable} (전부 True여야 정상)");

        // ---- 실제 서버가 보내는 모양: 모두 ReadStreamAsync·Classify를 거쳐 텍스트와 종료 사유까지 확인한다 ----
        StreamOutcome ioAfterStop; // 아래 '기억' 판정에서도 쓴다
        {
            // (i) 첫 청크가 역할만 알리는 청크 (content가 null)
            var roleFirst = await Read("data: {\"choices\":[{\"index\":0,\"delta\":{\"role\":\"assistant\",\"content\":null},\"finish_reason\":null}]}\n\n"
                + Chunk("a") + Chunk("b") + Last("stop") + DoneLine);
            bool roleNull = Track(roleFirst.Text == "ab" && roleFirst.Outcome.End == TranslationEnd.Complete
                && roleFirst.Outcome.FinishReason == "stop" && roleFirst.Outcome.BadChunks == 0);
            // (ii) 종료 청크 뒤에 choices가 빈 usage 청크가 오고 [DONE]이 온다 — 뒤의 빈 choices가 finish_reason을 지우면 안 된다
            var usageAfter = await Read(Chunk("a") + Last("length")
                + "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":2,\"total_tokens\":12}}\n\n" + DoneLine);
            bool usageTail = Track(usageAfter.Text == "a" && usageAfter.Outcome.FinishReason == "length"
                && usageAfter.Outcome.End == TranslationEnd.TruncatedByLimit && usageAfter.Outcome.DoneReceived && usageAfter.Outcome.BadChunks == 0);
            var usageStop = await Read(Chunk("a") + Last("stop")
                + "data: {\"choices\":[],\"usage\":{\"prompt_tokens\":10,\"completion_tokens\":2,\"total_tokens\":12}}\n\n" + DoneLine);
            bool usageStopOk = Track(usageStop.Outcome.FinishReason == "stop" && usageStop.Outcome.End == TranslationEnd.Complete && usageStop.Text == "a");
            // (iii) Ollama식 종료 청크: 빈 content와 finish_reason이 같은 청크에 온다 (빈 문자열은 본문이 아니다)
            var ollamaEnd = await Read(Chunk("a") + Chunk("b") + Chunk("", "stop") + DoneLine);
            bool ollamaFinal = Track(ollamaEnd.Text == "ab" && ollamaEnd.Outcome.FinishReason == "stop" && ollamaEnd.Outcome.End == TranslationEnd.Complete);
            // 종료 사유 뒤에 연결이 끊겨도(읽기 오류) 사유를 받았으면 정상이다
            ioAfterStop = await LmStudioClient.ReadStreamAsync(new FailingReader(Chunk("a") + Last("stop")), _ => { }, CancellationToken.None);
            bool ioAfterStopOk = Track(ioAfterStop.ReadFailed && ioAfterStop.End == TranslationEnd.Complete);

            // (iv) 취소와 끊김의 구분: Stream을 흉내 낸 입력으로 읽는 도중에 취소한다
            //  - 읽기가 걸린 채 취소 → OperationCanceledException으로 끝난다 (끊김 결과로 돌아오지 않는다)
            //  - 취소된 뒤 읽기 오류(IOException)가 나면 끊김 결과로 삼키지 않고 예외로 나간다 (호출부가 cts로 취소를 가려낸다)
            //  - 취소하지 않았는데 IOException이 나면 끊김 결과로 돌아온다 (위 io-cut과 같은 규칙을 Stream 경로로 확인)
            var cancelHang = await ReadThenCancelAsync(ioOnCancel: false);
            bool cancelIsOce = Track(cancelHang.Threw is OperationCanceledException && cancelHang.Outcome == null && cancelHang.Text == "a");
            var cancelIo = await ReadThenCancelAsync(ioOnCancel: true);
            bool cancelIoSurfaces = Track(cancelIo.Threw is IOException && cancelIo.Outcome == null && cancelIo.Text == "a");
            var dropped = await ReadThenCancelAsync(ioOnCancel: true, cancel: false);
            bool droppedIsCut = Track(dropped.Threw == null && dropped.Outcome is { End: TranslationEnd.Interrupted, ReadFailed: true } && dropped.Text == "a");
            output($"stream-real-shapes: role-null-first={roleNull} usage-after-length={usageTail} usage-after-stop={usageStopOk} ollama-final-chunk={ollamaFinal} " +
                   $"io-after-stop-complete={ioAfterStopOk} cancel-is-oce={cancelIsOce} cancel-then-io-surfaces={cancelIoSurfaces} drop-is-interrupted={droppedIsCut} (전부 True여야 정상)");
        }

        // ---- 잘림 안내 문구: 어떤 조건에서 어떤 문구인지. 원문 토큰은 실제 EstimateTokens(한글은 글자당 1토큰), 상한은 실제 OutputCap으로 만든다 ----
        {
            const TranslationEnd Cut = TranslationEnd.TruncatedByLimit;
            string Pick(int tokens, int ctx, TranslationService.ServerKind server, bool catalogModel)
            {
                int t = LanguageMaps.EstimateTokens(new string('가', tokens));
                int? sent = catalogModel ? TranslationService.OutputCap(t) : null; // 사용자 GGUF·외부 서버는 상한을 보내지 않는다
                return TranslationService.IncompleteStatusKey(Cut, server, sent, t, ctx)!;
            }
            var llama = TranslationService.ServerKind.LlamaCpp;
            bool capShort = Track(Pick(40, 8192, llama, true) == "popup.status.cut_cap");                       // 짧은 원문 + 카탈로그 → 상한이 원인
            bool capBoundary = Track(Pick(1487, 8192, llama, true) == "popup.status.cut_cap"                    // 경계: 5T+756 < 8192 ↔ T ≤ 1487
                && Pick(1488, 8192, llama, true) == "popup.status.cut_context"
                && Pick(667, 4096, llama, true) == "popup.status.cut_cap"                                       // 4096에서는 T ≤ 667
                && Pick(668, 4096, llama, true) == "popup.status.cut_context");
            bool ctxLong = Track(Pick(3000, 8192, llama, true) == "popup.status.cut_context");                  // 긴 원문 → 컨텍스트가 먼저 찰 수 있다
            bool ctxCustom = Track(Pick(40, 8192, llama, false) == "popup.status.cut_context"                   // 사용자 GGUF(상한 안 보냄) → 컨텍스트 문구
                && Pick(1, 32768, llama, false) == "popup.status.cut_context");
            bool others = Track(Pick(40, 8192, TranslationService.ServerKind.Ollama, true) == "popup.status.cut_cap"      // Ollama도 상한을 보냈으면 같은 판정
                && Pick(3000, 8192, TranslationService.ServerKind.Ollama, true) == "popup.status.cut_split"
                && Pick(40, 8192, TranslationService.ServerKind.Ollama, false) == "popup.status.cut_split"                // 사용자 GGUF(상한 안 보냄)
                && Pick(40, 8192, TranslationService.ServerKind.External, false) == "popup.status.cut_server");
            bool endings = Track(TranslationService.IncompleteStatusKey(TranslationEnd.Interrupted, llama, 300, 10, 8192) == "popup.status.interrupted"
                && TranslationService.IncompleteStatusKey(TranslationEnd.Interrupted, TranslationService.ServerKind.External, null, 10, 8192) == "popup.status.interrupted"
                && TranslationService.IncompleteStatusKey(TranslationEnd.Complete, llama, 300, 10, 8192) == null);
            output($"cut-wording: app-cap-short={capShort} boundary={capBoundary} context-long={ctxLong} context-custom-gguf={ctxCustom} ollama-server={others} interrupted-complete={endings} (전부 True여야 정상)");

            // 끊긴 응답의 모델은 LastWorkingModel로 기억하지 않는다. 판정은 실제 읽기 결과의 End로 한다
            bool remember = Track(TranslationService.ShouldRememberModel(stop.Outcome.End)                       // 정상 종료 → 기억
                && TranslationService.ShouldRememberModel(length.Outcome.End)                                   // 길이로 잘림 → 기억 (모델은 답을 냈다)
                && TranslationService.ShouldRememberModel(ioAfterStop.End)                                      // 사유를 받은 뒤 끊김 → 정상이므로 기억
                && !TranslationService.ShouldRememberModel(cut.End)                                             // 본문 도중 끊김 → 기억하지 않음
                && !TranslationService.ShouldRememberModel(eof.Outcome.End));                                   // 종료 신호 없이 끝남 → 기억하지 않음
            output($"remember-model: only-interrupted-skipped={remember} (True여야 정상)");
        }

        // ---- 유휴 종료: 요청이 진행 중이면 내리지 않고, 카운트는 어떤 경로로 나가도 0으로 돌아온다 ----
        const long Min = 60_000;
        bool decide = Track(
            EmbeddedEngine.ShouldUnloadIdle(true, 0, 5, 10 * Min, 0)                      // 유휴 시간 경과 → 내림
            && !EmbeddedEngine.ShouldUnloadIdle(true, 1, 5, 10 * Min, 0)                  // 요청 진행 중 → 안 내림
            && !EmbeddedEngine.ShouldUnloadIdle(false, 0, 5, 10 * Min, 0)                 // 내릴 프로세스 없음
            && !EmbeddedEngine.ShouldUnloadIdle(true, 0, 0, 10 * Min, 0)                  // 0분 = 유휴 종료 끔 (낡은 콜백도 안 내림)
            && !EmbeddedEngine.ShouldUnloadIdle(true, 0, 5, 4 * Min, 0)                   // 아직 모자람 (리셋 직후의 낡은 콜백)
            && EmbeddedEngine.ShouldUnloadIdle(true, 0, 5, 5 * Min - 500, 0)              // 경계: 타이머 오차 500ms 허용
            && !EmbeddedEngine.ShouldUnloadIdle(true, 0, 5, 5 * Min - 501, 0));
        bool llamaCount = Track(await CheckRequestCountAsync(EmbeddedEngine.BeginRequest, () => EmbeddedEngine.ActiveRequests));
        bool ollamaCount = Track(await CheckRequestCountAsync(OllamaEngine.BeginRequest, () => OllamaEngine.ActiveRequests));
        output($"idle-guard: decide={decide} llama-count={llamaCount} ollama-count={ollamaCount} (전부 True여야 정상)");

        // ---- 팝업 요청 상태: 시작 → 취소 → 같은 글 다시 입력 순서를 판단 함수로 따라가 본다 ----
        {
            var none = default(TranslationWindow.InFlightState);
            var (p1, s1) = TranslationWindow.PlanRequest(none, false, "A", "text A", 10, 3000);       // A 시작
            var (p2, s2) = TranslationWindow.PlanRequest(s1, false, "A", "text A", 10, 3000);         // 같은 A → 건너뜀
            var (p3, s3) = TranslationWindow.PlanRequest(s1, true, "A", "text A", 10, 3000);          // 다시 번역(force) → 시작
            var (p4, s4) = TranslationWindow.PlanRequest(s1, false, "E", "", 0, 3000);                // 입력을 지움 → 이전 요청 취소·상태 비움
            var (p5, s5) = TranslationWindow.PlanRequest(s4, false, "A", "text A", 10, 3000);         // 같은 A 다시 입력 → 번역해야 한다
            var (p6, s6) = TranslationWindow.PlanRequest(s1, false, "L", "long", 5000, 3000);         // 길이 초과로 바꿈 → 취소·상태 비움
            var (p7, s7) = TranslationWindow.PlanRequest(s6, false, "A", "text A", 10, 3000);         // 같은 A 다시 입력 → 번역해야 한다
            var (p8, _) = TranslationWindow.PlanRequest(s1, false, "B", "text B", 10, 3000);          // 다른 글 → 시작
            bool dup = Track(p1 == TranslationWindow.RequestPlan.Start && s1 is { Active: true, Signature: "A" }
                && p2 == TranslationWindow.RequestPlan.SkipDuplicate && s2 == s1
                && p3 == TranslationWindow.RequestPlan.Start && s3 == s1);
            bool afterEmpty = Track(p4 == TranslationWindow.RequestPlan.Empty && !s4.Active
                && p5 == TranslationWindow.RequestPlan.Start && s5.Active);
            bool afterTooLong = Track(p6 == TranslationWindow.RequestPlan.TooLong && !s6.Active
                && p7 == TranslationWindow.RequestPlan.Start && s7.Active && p8 == TranslationWindow.RequestPlan.Start);
            output($"request-plan: duplicate-skipped={dup} restart-after-empty={afterEmpty} restart-after-too-long={afterTooLong} (전부 True여야 정상)");
        }

        // ---- 응답 캐시 키의 모델: 조회 전에 "지금 답할 모델"을 정하는 판단 함수 (TranslateAsync가 그대로 쓴다) ----
        {
            var all = new[] { "m-a", "m-b", "m-c", "m-d" };
            bool order = Track(TranslationService.PickCandidates(all, "m-c").SequenceEqual(new[] { "m-c", "m-a", "m-b" }) // 마지막 성공 모델이 맨 앞, 최대 3개
                && TranslationService.PickCandidates(all, "")[0] == "m-a"
                && TranslationService.PickCandidates(all, "gone")[0] == "m-a"                                            // 목록에 없는 모델은 무시
                && TranslationService.PickCandidates(new[] { "only" }, "only").SequenceEqual(new[] { "only" }));
            bool resolve = Track(
                TranslationService.ResolveKeyModel(true, "ignored", all, "") == ""                                       // 내장: 모델 칸 무관
                && TranslationService.ResolveKeyModel(false, "m-x", all, "m-c") == "m-x"                                 // 지정 모델
                && TranslationService.ResolveKeyModel(false, "", all, "") == "m-a"                                       // 자동: 목록의 첫 후보
                && TranslationService.ResolveKeyModel(false, "  ", all, "m-c") == "m-c"                                  // 자동: 마지막 성공 모델 우선
                && TranslationService.ResolveKeyModel(false, "", null, "m-c") == null                                    // 목록을 모르면 미리 조회하지 않는다
                && TranslationService.ResolveKeyModel(false, "", Array.Empty<string>(), "m-c") == null);
            // 답할 모델이 바뀌면 키가 달라져 이전 모델의 결과가 돌아오지 않는다 (키 모델은 위 판단 함수가 낸 값)
            string Key(string? model) => LlmGuard.MakeKey("http://srv", model!, "Korean", "English", "", 0.2, "swap-check");
            LlmGuard.Store(Key(TranslationService.ResolveKeyModel(false, "", all, "")), "from-a", "m-a", "Korean");
            bool sameModelHits = Track(LlmGuard.TryGet(Key(TranslationService.ResolveKeyModel(false, "", all, "")), out var hitA) && hitA.Text == "from-a");
            bool otherModelMisses = Track(!LlmGuard.TryGet(Key(TranslationService.ResolveKeyModel(false, "", all, "m-c")), out _));
            output($"auto-model-key: order={order} resolve={resolve} same-model-hits={sameModelHits} other-model-misses={otherModelMisses} (전부 True여야 정상)");
        }

        // ---- 계측 계산 (--pairs): 고정 시각에서 값이 맞게 나오는지 ----
        {
            // 1000틱 = 1초로 두고: 시작 0, 엔진 준비 200ms, 첫 델타 500ms, 첫 본문 900ms, 끝 2500ms, 40글자, 서버 피크 2870MB
            string full = PairPerf.Format(0, 200, 500, 900, 2500, 40, 1000, 2870);
            bool computed = Track(full.Contains("engine-ready=0.20s") && full.Contains("first-delta=0.50s") && full.Contains("first-body=0.90s")
                && full.Contains("total=2.50s") && full.Contains("rate=20.0 chars/s") && full.Contains("out=40 chars")
                && full.Contains("chars, not tokens") && full.Contains("server-peak-ws=2870 MB"));
            string empty = PairPerf.Format(0, null, null, null, 2500, 0, 1000, null);
            bool missing = Track(empty.Contains("engine-ready=n/a") && empty.Contains("first-delta=n/a") && empty.Contains("rate=n/a")
                && empty.Contains("server-peak-ws=n/a") && empty.Contains("total=2.50s"));
            // 프로세스가 없으면 접근자는 null이어야 한다 (자체 검사에서는 엔진이 떠 있지 않다)
            bool noProcess = Track(EmbeddedEngine.PeakWorkingSetMegabytes() == null);
            output($"pair-perf: computed={computed} missing-na={missing} no-process-null={noProcess} (전부 True여야 정상)");
        }

        // ---- 복사 확인 문구: 경고가 떠 있던 결과는 복사 뒤 잠깐만 확인 문구를 보이고 경고로 돌아온다 (실제 창과 타이머) ----
        {
            double savedSeconds = TranslationWindow.CopyNoticeSeconds;
            bool shown, restored, newerWins, plainStays, keepsText;
            // 조건이 참이 될 때까지 기다린다 (느린 PC에서도 타이머가 돌 시간을 넉넉히 준다)
            static async Task<bool> WaitUntil(Func<bool> condition, int maxMs)
            {
                for (int waited = 0; waited < maxMs && !condition(); waited += 25) await Task.Delay(25);
                return condition();
            }
            try
            {
                TranslationWindow.CopyNoticeSeconds = 0.15; // 기본 2.5초를 기다리지 않는다
                var w = new TranslationWindow();
                var truncated = new TranslationService.Result("m", App.Settings.TargetLanguage, "번역문",
                    Outcome: new StreamOutcome("length", true, 0), IncompleteKey: "popup.status.cut_cap");
                var ok = new TranslationService.Result("m", App.Settings.TargetLanguage, "번역문", Outcome: new StreamOutcome("stop", true, 0));
                string warning = UiText.Get("popup.status.cut_cap"), copied = UiText.Get("popup.status.copied");

                w.ApplyResult(truncated, 1);
                bool warnShown = w.StatusText.Text == warning;
                w.ShowCopiedNotice();
                w.ShowCopiedNotice(); // 확인 문구가 떠 있는 동안 또 복사해도 경고를 잃지 않는다
                shown = warnShown && w.StatusText.Text == copied;
                restored = await WaitUntil(() => w.StatusText.Text == warning, 5000) && w.StatusText.TextWrapping == System.Windows.TextWrapping.Wrap;
                keepsText = w.OutputBox.Text == "번역문";

                // 확인 문구가 떠 있는 동안 새 결과가 오면 낡은 경고가 새 상태를 덮어쓰지 않는다 (복귀 함수를 직접 불러도, 타이머가 돌아도)
                w.ShowCopiedNotice();
                w.ApplyResult(ok, 1);
                string done = w.StatusText.Text;
                w.EndCopiedNotice();
                bool directNoop = w.StatusText.Text == done;
                await Task.Delay(500);
                newerWins = directNoop && w.StatusText.Text == done && done != warning && done != copied;

                // 경고가 없던 결과는 복사 확인 문구가 그대로 남는다 (기존 동작)
                w.ShowCopiedNotice();
                w.EndCopiedNotice();
                await Task.Delay(500);
                plainStays = w.StatusText.Text == copied;
            }
            finally { TranslationWindow.CopyNoticeSeconds = savedSeconds; }
            Track(shown && restored && newerWins && plainStays && keepsText);
            output($"copy-notice: shows-copied={shown} warning-restored={restored} newer-status-wins={newerWins} plain-stays={plainStays} translation-kept={keepsText} (전부 True여야 정상)");
        }

        // ---- 새 안내 문구: 두 언어 모두 있고 서로 달라야 한다 ----
        {
            string saved = UiText.Lang;
            bool texts = true;
            try
            {
                foreach (var key in new[] { "popup.status.cut_context", "popup.status.cut_cap", "popup.status.cut_split", "popup.status.cut_server", "popup.status.interrupted" })
                {
                    UiText.Lang = "en";
                    string en = UiText.Get(key);
                    UiText.Lang = "ko";
                    string ko = UiText.Get(key);
                    texts &= en != key && ko != key && en != ko;
                }
            }
            finally { UiText.Lang = saved; }
            Track(texts);
            output($"incomplete-text: both-languages={texts} (True여야 정상)");
        }

        return allOk;
    }

    // BeginRequest로 연 요청이 정상·예외·취소·이중 해제 어느 경로로 끝나도 진행 중 요청 수가 0으로 돌아오는지 확인한다.
    private static async Task<bool> CheckRequestCountAsync(Func<IDisposable> begin, Func<int> count)
    {
        bool ok = count() == 0;
        var first = begin();
        var second = begin();
        ok &= count() == 2;
        first.Dispose();
        first.Dispose(); // 이중 해제는 한 번만 센다
        ok &= count() == 1;
        second.Dispose();
        ok &= count() == 0;

        try { using var _ = begin(); throw new InvalidOperationException("실패 경로"); }
        catch (InvalidOperationException) { }
        ok &= count() == 0;

        using (var cts = new CancellationTokenSource())
        {
            cts.Cancel();
            try
            {
                using var _ = begin();
                await Task.Delay(1000, cts.Token); // 취소 경로
            }
            catch (OperationCanceledException) { }
        }
        ok &= count() == 0;
        return ok;
    }

    // 본문 한 청크("a")를 받은 뒤 읽기가 걸리는 Stream을 ReadStreamAsync에 넣어 본다 (StreamReader를 거치는 실제 경로).
    // cancel=true: 첫 본문을 받은 뒤 취소한다. ioOnCancel: 그때 Stream이 OperationCanceledException 대신 IOException을 던진다.
    // cancel=false: 취소 없이 Stream이 IOException을 던진다 (연결 끊김). 어느 경우든 5초 안에 끝나지 않으면 TimeoutException으로 돌려준다.
    private static async Task<(StreamOutcome? Outcome, Exception? Threw, string Text)> ReadThenCancelAsync(bool ioOnCancel, bool cancel = true)
    {
        using var cts = new CancellationTokenSource();
        var text = new System.Text.StringBuilder();
        var gotFirst = new TaskCompletionSource();
        using var stream = new ScriptedStream("data: {\"choices\":[{\"delta\":{\"content\":\"a\"},\"finish_reason\":null}]}\n\n",
            ioOnCancel, dropAfterFirst: !cancel);
        using var reader = new StreamReader(stream);
        var task = LmStudioClient.ReadStreamAsync(reader, d => { text.Append(d); gotFirst.TrySetResult(); }, cts.Token);

        if (cancel)
        {
            if (await Task.WhenAny(gotFirst.Task, Task.Delay(5000)) != gotFirst.Task)
                return (null, new TimeoutException("첫 본문을 받지 못했다"), text.ToString());
            cts.Cancel();
        }
        if (await Task.WhenAny(task, Task.Delay(5000)) != task)
            return (null, new TimeoutException("읽기가 끝나지 않았다"), text.ToString());
        try { return (await task, null, text.ToString()); }
        catch (Exception ex) { return (null, ex, text.ToString()); }
    }

    // 첫 읽기에서 한 청크를 주고, 그다음 읽기는 취소를 기다리거나(dropAfterFirst=false) 곧바로 연결이 끊긴 것처럼 IOException을 던지는 Stream
    private sealed class ScriptedStream : Stream
    {
        private readonly byte[] _first;
        private readonly bool _ioOnCancel, _dropAfterFirst;
        private bool _firstSent;

        public ScriptedStream(string first, bool ioOnCancel, bool dropAfterFirst)
        {
            _first = System.Text.Encoding.UTF8.GetBytes(first);
            _ioOnCancel = ioOnCancel;
            _dropAfterFirst = dropAfterFirst;
        }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!_firstSent)
            {
                _firstSent = true;
                _first.AsMemory().CopyTo(buffer); // 첫 청크는 StreamReader의 버퍼보다 작다
                return _first.Length;
            }
            if (_dropAfterFirst) throw new IOException("연결이 끊겼습니다.");
            try
            {
                await Task.Delay(Timeout.Infinite, cancellationToken);
                return 0;
            }
            catch (OperationCanceledException) when (_ioOnCancel)
            {
                throw new IOException("취소 뒤에 읽기 오류가 났습니다.");
            }
        }

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    // 줄을 몇 개 돌려준 뒤 연결이 끊긴 것처럼 IOException을 던지는 판독기
    private sealed class FailingReader : TextReader
    {
        private readonly Queue<string> _lines;

        public FailingReader(string sse) =>
            _lines = new Queue<string>(sse.Split('\n').Where(l => l.Length > 0));

        public override ValueTask<string?> ReadLineAsync(CancellationToken cancellationToken) =>
            _lines.Count > 0 ? new ValueTask<string?>(_lines.Dequeue()) : throw new IOException("연결이 끊겼습니다.");
    }
}
