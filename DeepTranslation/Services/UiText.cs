using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;

namespace DeepTranslation.Services;

/// <summary>앱 UI 문자열 (en/ko). XAML 요소의 Tag에 키를 적어 두면 Apply가 일괄 치환한다.</summary>
public static class UiText
{
    public static string Lang { get; set; } = "en";

    public static string Get(string key) =>
        Table.TryGetValue(key, out var v) ? (Lang == "ko" ? v.ko : v.en) : key;

    public static string Format(string key, params object[] args) => string.Format(Get(key), args);

    /// <summary>
    /// Tag="key"인 요소의 Text/Content/Header를 치환한다(키가 테이블에 있을 때만).
    /// "key.tip"이 있으면 ToolTip, "key.name"이 있으면 AutomationProperties.Name도 설정한다.
    /// </summary>
    public static void Apply(DependencyObject root)
    {
        foreach (var child in LogicalTreeHelper.GetChildren(root))
        {
            if (child is not DependencyObject d) continue;
            if (d is FrameworkElement { Tag: string key })
            {
                if (Table.ContainsKey(key))
                {
                    switch (d)
                    {
                        case TextBlock tb: tb.Text = Get(key); break;
                        case HeaderedContentControl h: h.Header = Get(key); break;
                        case ContentControl c: c.Content = Get(key); break;
                    }
                }
                if (Table.ContainsKey(key + ".tip")) ((FrameworkElement)d).ToolTip = Get(key + ".tip");
                if (Table.ContainsKey(key + ".name")) AutomationProperties.SetName(d, Get(key + ".name"));
            }
            Apply(d);
        }
    }

    private static readonly Dictionary<string, (string en, string ko)> Table = new()
    {
        ["title"] = ("Deep Translation Settings", "Deep Translation 설정"),
        ["save"] = ("Save", "저장"),
        ["cancel"] = ("Cancel", "취소"),

        // 메뉴
        ["nav.title"] = ("Settings", "설정"),
        ["nav.list.name"] = ("Settings categories", "설정 메뉴"),
        ["tab.engine"] = ("Engine", "번역 엔진"),
        ["tab.translation"] = ("Translation", "번역"),
        ["tab.hotkey"] = ("Hotkey", "단축키"),
        ["tab.general"] = ("General", "일반"),

        // 트레이·앱 알림
        ["tray.open"] = ("Open translation window", "번역 창 열기"),
        ["tray.update"] = ("Check for app updates", "앱 업데이트 확인"),
        ["tray.settings"] = ("Settings", "설정"),
        ["tray.exit"] = ("Exit", "종료"),
        ["app.already_running"] = ("Deep Translation is already running.\nCheck the tray icon on the right side of the taskbar.",
                                   "Deep Translation이 이미 실행 중입니다.\n작업 표시줄 오른쪽 트레이 아이콘을 확인하세요."),
        ["app.running.title"] = ("Deep Translation is running", "Deep Translation 실행 중"),
        ["app.running.single"] = ("Select text and press {0} to open the translation window.",
                                  "텍스트를 선택하고 {0} 키를 누르면 번역 창이 열립니다."),
        ["app.running.double"] = ("Select text and press {0} twice to open the translation window.",
                                  "텍스트를 선택하고 {0} 키를 두 번 누르면 번역 창이 열립니다."),
        ["app.nomodel.title"] = ("Model download required", "모델 다운로드 필요"),
        ["app.nomodel.body"] = ("Download a translation model in Settings before translating.",
                                "번역을 시작하려면 먼저 설정에서 번역 모델을 다운로드하세요."),
        ["update.title"] = ("Deep Translation Update", "Deep Translation 앱 업데이트"),
        ["update.balloon"] = ("New version v{0} is available — click to install the update.",
                              "새 버전(v{0})을 사용할 수 있습니다. 클릭하면 업데이트를 설치합니다."),
        ["update.confirm"] = ("New version v{0} is available. Install now?\nThe installer will run after downloading and restart the app.",
                              "새 버전(v{0})을 사용할 수 있습니다. 지금 설치할까요?\n다운로드 후 설치 프로그램이 실행되며 앱이 다시 시작됩니다."),
        ["update.downloading"] = ("Downloading v{0} installer…", "v{0} 설치 파일을 다운로드하는 중입니다…"),
        ["update.install_failed"] = ("Failed to start the update installer:\n{0}", "업데이트 설치를 시작하지 못했습니다:\n{0}"),
        ["err.unexpected"] = ("An unexpected error occurred:\n{0}", "예기치 않은 오류가 발생했습니다:\n{0}"),
        ["err.icon_missing"] = ("App icon resource was not found.", "앱 아이콘 리소스를 찾을 수 없습니다."),

        // 번역 창
        ["popup.pin.name"] = ("Pin window", "창 고정"),
        ["popup.pin.tip"] = ("Pin — keep the translation window open when clicking outside.",
                             "고정 — 다른 곳을 클릭해도 번역 창을 닫지 않습니다."),
        ["popup.settings.name"] = ("Settings", "설정"),
        ["popup.settings.tip"] = ("Settings", "설정"),
        ["popup.close.name"] = ("Close", "닫기"),
        ["popup.close.tip"] = ("Close (Esc)", "닫기 (Esc)"),
        ["popup.source"] = ("Source · Auto-detect", "원문 · 자동 감지"),
        ["popup.source.box.name"] = ("Source text", "원문"),
        ["popup.retranslate"] = ("Retranslate", "다시 번역"),
        ["popup.retranslate.tip"] = ("Ignore cache and generate again (Ctrl+Enter)",
                                     "캐시를 무시하고 새로 번역합니다 (Ctrl+Enter)."),
        ["popup.translation"] = ("Translation →", "번역 →"),
        ["popup.target.name"] = ("Target language", "번역 대상 언어"),
        ["popup.target.tip"] = ("Target language — changing this translates immediately.",
                                "번역 대상 언어 — 바꾸면 즉시 다시 번역합니다."),
        ["popup.copy"] = ("Copy", "복사"),
        ["popup.output.box.name"] = ("Translated text", "번역 결과"),
        ["popup.idle.single"] = ("Select text and press {0}.", "텍스트를 선택하고 {0} 키를 누르세요."),
        ["popup.idle.double"] = ("Select text and press {0} twice.", "텍스트를 선택하고 {0} 키를 두 번 누르세요."),
        ["popup.status.no_selection"] = ("No text selected. Select text and press the hotkey, or type directly.",
                                         "선택된 텍스트가 없습니다. 텍스트를 선택한 뒤 단축키를 누르거나 직접 입력하세요."),
        ["popup.status.empty_source"] = ("No text to translate. Enter source text.",
                                         "번역할 텍스트가 없습니다. 원문을 입력하세요."),
        ["popup.status.too_long"] = ("Source text is too long (~{0:N0} tokens, limit {1:N0}). Split it into shorter parts.",
                                     "원문이 너무 깁니다 (약 {0:N0}토큰, 한도 {1:N0}). 더 짧게 나누어 번역하세요."),
        ["popup.status.translating"] = ("Translating…", "번역 중…"),
        ["popup.status.ko_fallback"] = (" · Korean source → {0}", " · 한국어 원문 → {0}"),
        ["popup.status.cached"] = ("Done · cached{0} — click Retranslate to regenerate.",
                                   "완료 · 캐시{0} — 새로 번역하려면 '다시 번역'을 누르세요."),
        ["popup.status.done"] = ("Done · {0:0.0}s · {1:N0} chars{2}", "완료 · {0:0.0}초 · {1:N0}자{2}"),
        ["popup.status.need_model"] = ("Download a model in Settings → Engine first.",
                                       "먼저 설정 → 번역 엔진에서 모델을 다운로드하세요."),
        ["popup.status.err_empty"] = ("Error — the model returned an empty translation.",
                                      "오류 — 모델이 빈 번역 결과를 반환했습니다."),
        ["popup.status.err_engine"] = ("Error — failed to start the translation engine.",
                                       "오류 — 번역 엔진을 시작하지 못했습니다."),
        ["popup.status.err_server"] = ("Error — check the server connection.",
                                       "오류 — 서버 상태를 확인하세요."),
        ["popup.status.err_unexpected"] = ("An unexpected error occurred.", "예기치 않은 오류가 발생했습니다."),
        ["popup.status.copied"] = ("Translation copied to clipboard.", "번역문을 클립보드에 복사했습니다."),
        ["popup.status.copy_failed"] = ("Failed to access the clipboard. Please try again.",
                                        "클립보드에 접근하지 못했습니다. 다시 시도하세요."),

        // 엔진 — 모델
        ["engine.embedded"] = ("Built-in (recommended)", "내장 엔진 (권장)"),
        ["engine.external"] = ("External server", "외부 서버"),
        ["engine.model"] = ("Model", "모델"),
        ["engine.model.select.name"] = ("Select model", "모델 선택"),
        ["engine.model.list.name"] = ("Model list", "모델 목록"),
        // 목록을 펼친 동안 머리글에 보이는 안내 (선택한 모델 카드는 목록에만 한 번 보인다)
        ["engine.model.choose"] = ("Choose a model from the list below", "아래 목록에서 모델을 고르세요"),
        ["engine.model.choose.hint"] = ("The highlighted row is selected. Click a row to close the list.",
                                        "강조된 줄이 선택한 모델입니다. 줄을 누르면 목록이 접힙니다."),
        // 진행 막대 옆 버튼 (창 아래 [취소]와 구별한다). 모델·엔진 다운로드 공용
        ["download.cancel"] = ("Cancel download", "다운로드 취소"),
        ["engine.download"] = ("Download", "다운로드"),
        ["engine.download.resume"] = ("Resume download", "이어서 다운로드"),
        ["engine.delete"] = ("Delete", "삭제"),
        ["model.downloaded"] = ("Downloaded ✓", "다운로드 완료 ✓"),
        ["model.not_downloaded"] = ("Not downloaded", "다운로드 안 됨"),
        ["model.partial"] = ("Partly downloaded ({0})", "일부 받음 ({0})"),
        ["model.ready"] = ("Downloaded — ready to use.", "다운로드 완료 — 바로 사용할 수 있습니다."),
        ["model.required"] = ("Download required for built-in translation ({0}, once).",
                              "내장 번역에 필요합니다 ({0}, 1회 다운로드)."),
        ["model.partial.status"] = ("Partly downloaded ({0} of {1}). Press 'Resume download' to continue, or Delete to remove the partial file.",
                                    "일부 받음 ({0} / {1}). '이어서 다운로드'를 누르면 이어받고, '삭제'를 누르면 받다 만 파일을 지웁니다."),
        ["model.size"] = ("{0} download", "다운로드 {0}"),
        ["model.run"] = ("~{0} GB to run", "실행 약 {0} GB"),
        // 모델 줄 툴팁: 실행 메모리(RunGb)는 README 표 기준의 추정값이다
        ["model.run.estimate"] = ("Memory to run is an estimate, not a measured value.",
                                  "실행 메모리는 추정값입니다 (직접 측정한 값이 아닙니다)."),
        ["model.source.maker"] = ("Published by {0}", "제작사 배포: {0}"),
        ["model.source.convert"] = ("GGUF conversion: {0}", "GGUF 변환: {0}"),
        // 모델 한 줄 설명: README의 모델 표("Notes" 열)와 THIRD-PARTY-NOTICES.txt에 근거가 있는 사실만 쓴다. 품질 비교 표현은 쓰지 않는다.
        ["model.desc.qwen3.5-4b"] = ("Default model. General-purpose, supports 201 languages and dialects",
                                     "기본 모델. 201개 언어·방언을 지원하는 범용 모델"),
        ["model.desc.hy-mt3-7b"] = ("Translation-only model (102 languages), largest in this list",
                                    "번역 전용 모델(102개 언어), 이 목록에서 가장 큰 크기"),
        ["model.desc.hy-mt3-1.8b"] = ("Translation-only model (102 languages) with low memory use",
                                      "메모리가 적은 번역 전용 모델(102개 언어)"),
        ["model.desc.qwen3-4b-instruct-2507"] = ("Previous-generation Qwen general-purpose model",
                                                 "이전 세대 Qwen 범용 모델"),
        ["model.desc.gemma-4-e4b-it"] = ("Google general-purpose model, over 140 languages",
                                         "Google 범용 모델, 140개 이상 언어 지원"),
        ["download.cancelled"] = ("Download stopped. Restart to resume.",
                                  "다운로드가 중단되었습니다. 다시 시작하면 이어서 다운로드합니다."),
        ["download.failed"] = ("Download failed: {0}", "다운로드에 실패했습니다: {0}"),
        // 실패 뒤 받다 만 파일(.part)이 남아 있을 때만 붙인다 (크기·해시 불일치는 .part를 지우므로 붙지 않는다)
        ["download.failed.resume"] = ("\nPress the button again to resume.", "\n다시 누르면 이어받습니다."),
        // 서버가 파일을 줄 수 없다고 답한 실패(HTTP 4xx, 408·429 제외)에는 이어받기 대신 붙인다
        ["download.failed.unavailable"] = ("\nThis file cannot be downloaded now. Check for an app update.",
                                           "\n지금은 이 파일을 받을 수 없습니다. 앱 업데이트를 확인하세요."),
        ["retired.delete.failed"] = ("Some files could not be deleted:\n\n{0}\n\n{1}",
                                     "일부 파일을 삭제하지 못했습니다:\n\n{0}\n\n{1}"),
        ["download.verifying"] = ("Verifying the downloaded file…", "내려받은 파일을 확인하는 중입니다…"),
        ["download.integrity.mismatch"] = ("The downloaded file does not match its checksum, so it was deleted.\nCheck for an app update, or try again later.",
                                           "내려받은 파일이 체크섬과 맞지 않아 삭제했습니다.\n앱 업데이트를 확인하거나 나중에 다시 시도하세요."),
        ["download.disk_full"] = ("Not enough free space on drive {0}. Needed: {1}, free: {2}. Free up space and try again.",
                                  "{0} 드라이브의 여유 공간이 부족합니다. 필요: {1}, 현재 여유: {2}. 공간을 확보한 뒤 다시 시도하세요."),
        ["download.ram_warning"] = ("'{0}' is estimated to need about {1} GB of memory to run (not measured), but this PC has {2} of RAM.\n" +
                                    "It can still run if the graphics card has enough memory (VRAM). Otherwise it can be slow or fail to start.\n\nDownload anyway?",
                                    "'{0}' 모델은 실행에 메모리가 약 {1} GB 필요할 것으로 추정되지만(직접 측정한 값이 아닙니다), 이 PC의 RAM은 {2}입니다.\n" +
                                    "그래픽 카드 메모리(VRAM)가 충분하면 실행될 수 있습니다. 그렇지 않으면 느리거나 시작하지 못할 수 있습니다.\n\n그래도 받을까요?"),
        ["download.switch_confirm"] = ("Switch to '{0}', which you just downloaded?\nCurrently selected: {1}",
                                       "방금 받은 '{0}' 모델로 바꿀까요?\n지금 선택된 모델: {1}"),
        ["model.replaced"] = ("The previous model ({0}) was replaced by {1}. Download the new file to use it.",
                              "이전 모델({0})이 {1}로 교체되었습니다. 새 파일을 받아야 합니다."),
        // 후속 모델로 교체된 것이 아니라 목록에서 뺀 모델 (ModelCatalog.RetiredModel.Removed). 뺀 이유는 쓰지 않는다
        ["model.removed"] = ("{0} was removed from the model list. {1} is selected instead. Download the new file to use it.",
                             "{0} 모델은 목록에서 빠졌습니다. 대신 {1} 모델을 선택했습니다. 새 파일을 받아야 합니다."),
        // 뺀 모델의 파일이 모델 폴더에 남아 있을 때만 붙인다. 사용자 GGUF로 고른 파일은 옛 파일 정리 대상에서 빠진다
        ["model.removed.reuse"] = ("To keep using the {0} file you downloaded, choose it under 'My GGUF file' before deleting the previous-version files.",
                                   "받아 둔 {0} 파일을 계속 쓰려면, 이전 버전 파일을 삭제하기 전에 '내 GGUF 파일'에서 그 파일을 선택하세요."),
        ["retired.found"] = ("Model files from a previous version: {0} ({1})", "이전 버전의 모델 파일 {0}개 ({1})"),
        ["retired.delete"] = ("Delete", "삭제"),
        ["retired.delete.name"] = ("Delete model files from a previous version", "이전 버전의 모델 파일 삭제"),
        ["retired.confirm"] = ("Delete these model files from a previous version? They are no longer used.\n\n{0}",
                               "이전 버전의 모델 파일을 삭제할까요? 지금은 쓰지 않는 파일입니다.\n\n{0}"),
        // 자동 설정(ModelProfile) 안내 한 줄 — 읽기 전용, 끄기는 settings.json의 UseModelProfile
        ["profile.on"] = ("Auto settings: {0} family ({1})", "자동 설정: {0} 계열 ({1})"),
        ["profile.temp"] = ("temperature {0}", "온도 {0}"),
        ["profile.userturn"] = ("official translation instruction", "공식 번역 지시문"),
        ["profile.thinkoff"] = ("thinking off", "생각 끄기"),
        ["profile.none"] = ("Auto settings: none — temperature {0}, other values from the server defaults",
                            "자동 설정 없음 — 온도 {0}, 나머지는 서버 기본값"),
        ["profile.off"] = ("Auto settings: off (UseModelProfile in settings.json) — temperature {0}, other values from the server defaults",
                           "자동 설정 꺼짐 (settings.json의 UseModelProfile) — 온도 {0}, 나머지는 서버 기본값"),
        ["profile.server_auto"] = ("Auto settings: chosen from the name of the model the server uses",
                                   "자동 설정: 서버가 쓰는 모델의 이름으로 정합니다"),
        ["download.close_confirm"] = ("A download is in progress.\nClosing Settings will stop the download (you can resume it later). Close anyway?",
                                      "다운로드가 진행 중입니다.\n창을 닫으면 다운로드가 중단됩니다 (나중에 이어서 다운로드할 수 있습니다). 창을 닫을까요?"),
        ["download.progress.model.name"] = ("Model download progress", "모델 다운로드 진행률"),
        ["download.progress.engine.name"] = ("Engine download progress", "엔진 다운로드 진행률"),
        ["delete.failed"] = ("Delete failed: {0}", "삭제에 실패했습니다: {0}"),
        ["delete.confirm"] = ("Delete model file '{0}' ({1})?", "'{0}' 모델 파일({1})을 삭제할까요?"),
        ["delete.confirm.partial"] = ("Delete the partly downloaded file of '{0}' ({1})?", "'{0}' 모델의 받다 만 파일({1})을 삭제할까요?"),
        // 배지: '권장'(기본 모델 표시)과 용도 태그 하나. 용도 태그는 모든 카탈로그 모델에 있다
        ["model.tag.recommended"] = ("recommended", "권장"),
        ["model.tag.general"] = ("general-purpose", "범용"),
        ["model.tag.mt"] = ("translation-only", "번역 전용"),
        ["license.apache"] = ("Apache-2.0 · commercial use allowed", "Apache-2.0 · 상업 이용 가능"),
        ["license.custom"] = ("Check the model's own license", "모델 배포처의 라이선스 확인 필요"),
        ["custom.name"] = ("My GGUF file", "내 GGUF 파일"),
        ["custom.path.name"] = ("GGUF file path", "GGUF 파일 경로"),
        ["custom.detail"] = ("Reuse a model from LM Studio etc. — no extra download",
                             "LM Studio 등의 모델 재사용 — 추가 다운로드 없음"),
        ["custom.browse"] = ("Browse…", "찾아보기…"),
        // 어느 폴더가 먼저 열리는지는 쓰지 않는다 (LM Studio 유무, 남은 옛 모델 파일에 따라 다르다)
        ["custom.none"] = ("Press 'Browse…' to choose a .gguf file.",
                           "'찾아보기…'를 눌러 GGUF 파일을 선택하세요."),
        ["custom.ready"] = ("Runs this file directly (no copy). Check the model's license yourself.",
                            "파일을 복사하지 않고 직접 실행합니다. 모델 라이선스는 직접 확인하세요."),
        ["custom.missing"] = ("File not found. Choose it again.", "파일을 찾을 수 없습니다. 다시 선택하세요."),

        // 엔진 — 바이너리·업데이트·메모리
        ["engine.binary"] = ("Engine runtime", "실행 엔진"),
        ["engine.binary.download"] = ("Download engine", "엔진 다운로드"),
        ["engine.auto.llama"] = ("Auto: llama.cpp {0} · GPU (Vulkan), CPU fallback",
                                 "자동: llama.cpp {0} · GPU(Vulkan), 실패 시 CPU"),
        ["engine.auto.ollama"] = ("Auto: Ollama {0} (Smart App Control detected)",
                                  "자동: Ollama {0} (스마트 앱 컨트롤 감지됨)"),
        ["engine.installed"] = ("Installed ✓", "설치 완료 ✓"),
        ["engine.cpu"] = ("running on CPU (GPU start failed before)", "CPU로 실행 중 (이전 GPU 시작 실패)"),
        ["engine.missing.llama"] = ("Not downloaded yet (~33 MB, automatic on first translation).",
                                    "다운로드 안 됨 — 첫 번역 시 자동으로 다운로드합니다 (약 33MB)."),
        ["engine.missing.ollama"] = ("Not downloaded yet (~1.4 GB download, 119 MB kept, automatic on first translation).",
                                     "다운로드 안 됨 — 첫 번역 시 자동으로 다운로드합니다 (약 1.4GB 다운로드 후 119MB 저장)."),
        ["engine.update.check"] = ("Check for engine updates", "엔진 업데이트 확인"),
        ["engine.update.checking"] = ("Checking GitHub for a newer llama.cpp…",
                                      "GitHub에서 새 llama.cpp 버전을 확인하는 중입니다…"),
        ["engine.update.latest"] = ("Up to date ({0}).", "최신 엔진 버전입니다 ({0})."),
        ["engine.update.available"] = ("{0} available — newer builds add speedups and new model support.",
                                       "{0} 버전을 사용할 수 있습니다. 속도 개선과 새 모델 지원이 포함됩니다."),
        ["engine.update.install"] = ("Install {0}", "{0} 설치"),
        ["engine.update.done"] = ("Updated to {0} ✓", "{0} 버전으로 업데이트했습니다 ✓"),
        ["engine.update.failed"] = ("Engine update check failed: {0}", "엔진 업데이트 확인에 실패했습니다: {0}"),
        ["engine.version.reset"] = ("Revert to default version", "기본 버전으로 되돌리기"),
        ["engine.gpu.retry"] = ("Retry GPU", "GPU 다시 시도"),
        ["engine.gpu.retried"] = ("GPU will be tried again on the next translation.",
                                  "다음 번역부터 GPU를 다시 시도합니다."),
        ["engine.context"] = ("Context length", "컨텍스트 길이"),
        ["engine.context.hint"] = ("Longer fits longer text but uses more memory.",
                                   "길수록 긴 글을 번역할 수 있지만 메모리를 더 사용합니다."),
        ["ctx.default"] = ("default", "기본"),
        ["engine.idle"] = ("Unload when idle", "유휴 시 메모리 회수"),
        ["engine.idle.hint"] = ("Frees RAM/VRAM when unused. Reloads on the next translation.",
                                "사용하지 않으면 RAM/VRAM을 반환하고, 다음 번역 시 자동으로 다시 시작합니다."),
        ["idle.never"] = ("Never", "사용 안 함"),
        ["idle.min"] = ("After {0} min", "{0}분 후"),

        // 외부 서버
        ["server.url"] = ("Server", "서버"),
        ["server.address.name"] = ("Server address", "서버 주소"),
        ["server.detect"] = ("Find automatically", "자동 찾기"),
        ["server.detecting"] = ("Looking for local servers…", "로컬 서버를 찾는 중입니다…"),
        ["server.detect.none"] = ("No server on the usual ports. Start the server first (LM Studio: Developer → Start Server).",
                                  "기본 포트에서 서버를 찾지 못했습니다. 서버를 먼저 실행하세요 (LM Studio: Developer → Start Server)."),
        ["server.test"] = ("Test", "연결 테스트"),
        ["server.hint"] = ("Pick a preset or enter any OpenAI-compatible address. A trailing /v1 is fine.",
                           "프리셋을 선택하거나 OpenAI 호환 주소를 입력하세요. 끝에 /v1이 있어도 됩니다."),
        ["server.privacy"] = ("With an external server, the text you translate is sent to that server. With a local server on this PC, the text does not leave the PC.",
                              "외부 서버를 사용하면 번역할 텍스트가 그 서버로 전송됩니다. 이 PC의 로컬 서버는 PC 밖으로 나가지 않습니다."),
        ["server.ok"] = ("Connected — {0} model(s) available.",
                         "연결에 성공했습니다. 사용 가능한 모델이 {0}개 있습니다."),
        ["server.fail"] = ("Connection failed — check that the server is running and verify the address and API key.",
                           "연결에 실패했습니다. 서버 실행 여부와 주소, API 키를 확인하세요."),
        ["server.apikey"] = ("API key (optional)", "API 키 (선택)"),
        ["server.apikey.hint"] = ("Only if the server requires one. Sent to this server only.",
                                  "서버가 요구할 때만 입력하세요. 위 서버로만 전송됩니다."),
        ["server.model"] = ("Model", "모델"),
        // 자동 선택 동작: 마지막으로 성공한 모델 → 서버 목록 순서(LM Studio는 로드된 모델이 앞) 중 앞의 모델 (TranslationService)
        ["server.model.auto"] = ("(auto — server's first model, loaded first)", "(자동 — 서버의 첫 모델, 로드된 모델 우선)"),
        ["server.model.hint"] = ("Auto tries the last model that worked, then the first models in the server's list (LM Studio lists loaded models first).",
                                 "자동으로 두면 마지막으로 성공한 모델을 먼저 쓰고, 다음은 서버 목록의 앞쪽 모델을 씁니다 (LM Studio는 로드된 모델이 앞에 옵니다)."),
        ["server.refresh"] = ("Refresh", "새로고침"),

        // 서비스 오류
        ["err.download_http"] = ("HTTP {0}: {1}", "HTTP {0}: {1}"),
        ["err.download_size"] = ("Downloaded file size does not match expected size ({0:N0} / {1:N0} bytes). The file was deleted. Check for an app update.",
                                 "다운로드한 파일 크기가 예상과 다릅니다 ({0:N0} / {1:N0}바이트). 파일을 삭제했습니다. 앱 업데이트를 확인하세요."),
        ["err.server_auth"] = ("The server rejected the request (HTTP {0}). Check the API key in Settings.",
                               "서버가 요청을 거부했습니다 (HTTP {0}). 설정의 API 키를 확인하세요."),
        ["err.server_apikey_hint"] = ("Check the API key in Settings.\n", "설정의 API 키를 확인하세요.\n"),
        ["err.server_http"] = ("Translation server error (HTTP {0})\n{1}{2}",
                               "번역 서버 오류가 발생했습니다 (HTTP {0})\n{1}{2}"),
        ["err.server_msg"] = ("Translation server error: {0}", "번역 서버 오류가 발생했습니다: {0}"),
        ["err.empty_response"] = ("(empty response body)", "(응답 본문 없음)"),
        ["err.server_connect"] = ("Cannot connect to the translation server ({0}).\n\n" +
                                  "1. Check that the server (LM Studio, Ollama, etc.) is running.\n" +
                                  "2. Check the server address in Settings.\n" +
                                  "   (LM Studio: http://localhost:1234 · Ollama: http://localhost:11434)\n" +
                                  "3. Check that a chat model is ready.",
                                  "번역 서버({0})에 연결할 수 없습니다.\n\n" +
                                  "1. 서버(LM Studio, Ollama 등)가 실행 중인지 확인하세요.\n" +
                                  "2. 설정의 서버 주소를 확인하세요.\n" +
                                  "   (LM Studio: http://localhost:1234 · Ollama: http://localhost:11434)\n" +
                                  "3. 채팅용 모델이 준비되어 있는지 확인하세요."),
        ["err.server_no_models"] = ("No chat models are available on the server.\nLoad a model on the server and try again.",
                                    "서버에 사용 가능한 채팅 모델이 없습니다.\n서버에서 모델을 로드한 뒤 다시 시도하세요."),
        ["err.model_no_output_embedded"] = ("Model '{0}' did not produce a translation.\nPlease try again in a moment.",
                                            "'{0}' 모델이 번역 결과를 생성하지 못했습니다.\n잠시 후 다시 시도하세요."),
        ["err.model_no_output_server"] = ("Model '{0}' did not produce a translation.\nThe model may not be loaded in memory. Try loading it on the server.",
                                          "'{0}' 모델이 번역 결과를 생성하지 못했습니다.\n모델이 메모리에 로드되지 않았을 수 있습니다. 서버에서 모델을 직접 로드하세요."),
        ["err.translate_failed"] = ("Translation failed.", "번역에 실패했습니다."),
        ["err.custom_model_unset"] = ("No GGUF file is selected.\nChoose a file in Settings → Engine.",
                                      "사용할 GGUF 파일이 지정되지 않았습니다.\n설정 → 번역 엔진에서 파일을 선택하세요."),
        ["err.custom_model_missing"] = ("GGUF file not found:\n{0}\nChoose a file in Settings → Engine.",
                                        "GGUF 파일을 찾을 수 없습니다:\n{0}\n설정 → 번역 엔진에서 파일을 다시 선택하세요."),
        ["err.unknown_model"] = ("Unknown built-in model: {0}\nSelect a model in Settings → Engine.",
                                 "알 수 없는 내장 모델입니다: {0}\n설정 → 번역 엔진에서 모델을 선택하세요."),
        ["err.model_not_downloaded"] = ("Model '{0}' is not downloaded yet.\nDownload it in Settings → Engine.",
                                        "'{0}' 모델이 아직 다운로드되지 않았습니다.\n설정 → 번역 엔진에서 모델을 다운로드하세요."),

        // 번역
        ["target"] = ("Target language", "번역 대상 언어"),
        ["target.korean"] = ("If source is Korean", "원문이 한국어일 때"),
        ["target.korean.tip"] = ("Language to translate into when the copied text is already Korean.",
                                 "복사한 텍스트가 이미 한국어일 때 대신 번역할 언어를 선택합니다."),
        ["glossary"] = ("Glossary", "용어집"),
        ["glossary.hint"] = ("One per line: source = target (e.g. LM Studio = LM Studio).",
                             "한 줄에 하나씩 '원어 = 번역어' 형식으로 입력하세요 (예: LM Studio = LM Studio)."),

        // 단축키
        ["hotkey"] = ("Translation hotkey", "번역 단축키"),
        ["hotkey.box.tip"] = ("Click, then press the key combination.", "클릭한 뒤 원하는 키 조합을 누르세요."),
        ["hotkey.double"] = ("Press twice to trigger", "두 번 눌러 실행"),
        ["hotkey.reset"] = ("Default", "기본값"),
        ["hotkey.invalid"] = ("Letter/number keys need Ctrl, Alt, or Win. (F1–F24 can be used alone.)",
                              "문자·숫자 키는 Ctrl, Alt, Win 중 하나와 조합해야 합니다 (F1–F24는 단독으로 사용할 수 있습니다)."),
        ["hotkey.copy"] = ("Uses Ctrl+C, C — press Ctrl+C twice quickly to copy and translate.",
                           "복사 단축키(Ctrl+C)와 같습니다. Ctrl을 누른 채 C를 빠르게 두 번 누르면 실행됩니다."),
        ["hotkey.double.desc"] = ("Press {0} twice quickly to copy the selection and translate.",
                                  "{0} 키를 빠르게 두 번 누르면 선택한 텍스트를 복사해 번역합니다."),
        ["hotkey.single.desc"] = ("Press {0} to copy the selection and translate.",
                                  "{0} 키를 누르면 선택한 텍스트를 복사해 번역합니다."),
        ["hotkey.enabled"] = ("Enable hotkey", "단축키 사용"),
        ["hotkey.tray.double"] = ("{0} ×2", "{0} 두 번"),
        ["hotkey.hook_failed"] = ("Failed to install the keyboard hook.", "키보드 훅 설치에 실패했습니다."),

        // 일반
        ["appearance"] = ("Appearance", "화면"),
        ["ui.language"] = ("Language", "언어"),
        ["popup.theme"] = ("Theme", "테마"),
        ["popup.theme.tip"] = ("System follows the Windows light/dark setting.",
                               "시스템 기본은 Windows의 라이트/다크 설정을 따릅니다."),
        ["theme.system"] = ("System", "시스템 기본"),
        ["theme.light"] = ("Light", "라이트"),
        ["theme.dark"] = ("Dark", "다크"),
        ["popup.cursor"] = ("Show translation window near mouse cursor", "번역 창을 마우스 커서 근처에 표시"),
        ["popup.focus"] = ("Close translation window when clicking outside", "창 밖 클릭 시 번역 창 닫기"),
        ["startup"] = ("Startup", "시작"),
        ["startup.run"] = ("Run at Windows startup", "Windows 시작 시 자동 실행"),
        ["startup.update"] = ("Check for app updates daily", "앱 새 버전 자동 확인 (하루 1회)"),
        ["startup.update.tip"] = ("Checks GitHub Releases and notifies from the tray.",
                                  "GitHub Releases에서 앱 새 버전을 확인하고 트레이로 알립니다."),

        ["save.nomodel"] = ("Model '{0}' is not downloaded yet.\nDownload it in Settings → Engine to translate.",
                            "선택한 모델('{0}')이 아직 다운로드되지 않았습니다.\n설정 → 번역 엔진에서 다운로드하세요."),
        ["save.nocustom"] = ("The selected GGUF file was not found.\nChoose a file in Settings → Engine.",
                             "선택한 GGUF 파일을 찾을 수 없습니다.\n설정 → 번역 엔진에서 파일을 선택하세요."),

        // 무결성·엔진 안내 (UpdateChecker·EmbeddedEngine·OllamaEngine) — 오류·상태 문구는 쓸 때마다 Get으로 읽는다
        ["update.check.failed"] = ("Could not check for updates. Check your internet connection and try again later.",
                                   "업데이트 정보를 확인하지 못했습니다. 인터넷 연결을 확인하고 나중에 다시 시도하세요."),
        ["update.latest"] = ("You are up to date (v{0}).", "최신 버전입니다 (v{0})."),
        ["update.integrity.unavailable"] = (
            "The installer could not be verified, so it was not run.\nThis release has no usable checksum for it. Download it yourself from the release page:\n{0}",
            "설치 파일을 확인할 수 없어 실행하지 않았습니다.\n이 릴리스에 설치 파일의 체크섬이 없거나 읽을 수 없습니다. 릴리스 페이지에서 직접 받아 설치하세요:\n{0}"),
        ["update.integrity.mismatch"] = (
            "The downloaded installer does not match its checksum. It was deleted and not run.\nTry again later, or download it yourself from the release page:\n{0}",
            "내려받은 설치 파일이 체크섬과 맞지 않습니다. 파일을 삭제했고 실행하지 않았습니다.\n나중에 다시 시도하거나 릴리스 페이지에서 직접 받으세요:\n{0}"),
        ["engine.integrity.mismatch"] = (
            "The downloaded engine file failed the integrity check. It was deleted and not used.\nCheck your network and try again.",
            "내려받은 번역 엔진 파일이 무결성 검사를 통과하지 못했습니다. 파일을 삭제했고 사용하지 않았습니다.\n네트워크 상태를 확인하고 다시 시도하세요."),
        ["engine.integrity.lookup"] = (
            "Could not get the engine's checksum from GitHub (network error or too many requests). The engine was not installed.\nTry again later.",
            "GitHub에서 번역 엔진의 체크섬을 가져오지 못했습니다 (네트워크 오류 또는 요청 한도 초과). 엔진을 설치하지 않았습니다.\n나중에 다시 시도하세요."),
        ["engine.integrity.nodigest"] = (
            "GitHub shows no checksum for this engine build, so it was not installed for safety.\nUse 'Revert to default version', or try again later.",
            "이 엔진 빌드에는 GitHub가 제공하는 체크섬이 없어 안전을 위해 설치하지 않았습니다.\n'기본 버전으로 되돌리기'를 쓰거나 나중에 다시 시도하세요."),
        ["engine.sac.blocked"] = (
            "Windows Smart App Control blocked the translation engine (llama-server.exe).\nSmart App Control does not allow exceptions for single apps.\n\nWhat you can do:\n" +
            "1. In Settings → Engine, switch to 'External server' and connect to LM Studio (it is signed, so it is not blocked).\n" +
            "2. Or turn off Smart App Control in Windows Settings → Privacy & security → Windows Security → App & browser control.",
            "Windows 스마트 앱 컨트롤이 번역 엔진(llama-server.exe)의 실행을 차단했습니다.\n스마트 앱 컨트롤은 앱별 예외를 지원하지 않습니다.\n\n해결 방법:\n" +
            "1. 설정 → 번역 엔진에서 '외부 서버' 모드로 LM Studio에 연결하세요 (서명된 앱이라 차단되지 않습니다).\n" +
            "2. 또는 Windows 설정 → 개인 정보 및 보안 → Windows 보안 → 앱 및 브라우저 컨트롤에서 스마트 앱 컨트롤을 끄세요."),
        ["engine.err.start"] = ("The built-in translation engine could not start.\nIf the PC is short of memory, choose a smaller model in Settings → Engine.",
                                "내장 번역 엔진을 시작하지 못했습니다.\n메모리가 부족하면 설정 → 번역 엔진에서 더 작은 모델을 선택하세요."),
        ["engine.err.nocustom"] = ("No GGUF file is chosen.\nChoose a file in Settings → Engine.",
                                   "사용할 GGUF 파일이 지정되지 않았습니다.\n설정 → 번역 엔진에서 파일을 선택하세요."),
        ["engine.err.unknownmodel"] = ("Unknown built-in model: {0}", "알 수 없는 내장 모델입니다: {0}"),
        ["engine.err.filemissing"] = ("The GGUF file was not found:\n{0}", "GGUF 파일을 찾을 수 없습니다:\n{0}"),
        ["engine.err.notdownloaded"] = ("The model is not downloaded yet.\nDownload '{0}' in Settings → Engine.",
                                        "모델이 아직 다운로드되지 않았습니다.\n설정 → 번역 엔진에서 '{0}' 모델을 다운로드하세요."),
        ["engine.err.llama.launch"] = ("Could not run llama-server: {0}", "llama-server 실행에 실패했습니다: {0}"),
        ["engine.err.llama.noexe"] = ("llama-server.exe was not found in the downloaded engine.",
                                      "다운로드한 번역 엔진에서 llama-server.exe를 찾지 못했습니다."),
        ["engine.err.ollama.launch"] = ("Could not run Ollama: {0}", "Ollama 실행에 실패했습니다: {0}"),
        ["engine.err.ollama.exited"] = ("The Ollama server stopped while starting.", "Ollama 서버가 기동 중 종료되었습니다."),
        ["engine.err.ollama.timeout"] = ("The Ollama server did not start in time.", "Ollama 서버 기동이 시간 내에 완료되지 않았습니다."),
        ["engine.err.ollama.client"] = ("Could not run the Ollama client.", "Ollama 클라이언트를 실행하지 못했습니다."),
        ["engine.err.ollama.register"] = ("Could not register the model with Ollama:\n{0}", "Ollama 모델 등록에 실패했습니다:\n{0}"),
        ["engine.err.ollama.noexe"] = ("ollama.exe was not found in the downloaded engine.",
                                       "다운로드한 번역 엔진에서 ollama.exe를 찾지 못했습니다."),
        ["engine.status.loading"] = ("Loading model… ({0})", "모델 로딩 중… ({0})"),
        ["engine.status.downloading"] = ("Downloading the translation engine… (once)", "번역 엔진 다운로드 중… (1회)"),
        ["engine.status.downloading.mb"] = ("Downloading the translation engine… {0} MB (once)", "번역 엔진 다운로드 중… {0} MB (1회)"),
        ["engine.status.preparing"] = ("Preparing the translation engine…", "번역 엔진 준비 중…"),
        ["engine.status.registering"] = ("Registering the model…", "모델 등록 중…"),
        ["engine.log.tail"] = ("Log (last lines, {0}):", "로그 (마지막 부분, {0}):"),
        ["engine.log.unreadable"] = ("(Could not read the log: {0})", "(로그를 읽을 수 없습니다: {0})"),
        ["update.download.failed"] = (
            "Downloading the installer failed. Check your network and try again later, or download it from the release page:\n{0}",
            "설치 파일을 내려받지 못했습니다. 네트워크를 확인하고 나중에 다시 시도하거나 릴리스 페이지에서 직접 받으세요:\n{0}"),
        ["engine.download.failed"] = (
            "Downloading the translation engine failed. Check your network and try again.",
            "번역 엔진을 내려받지 못했습니다. 네트워크 상태를 확인하고 다시 시도하세요."),
        ["engine.err.zip.unsafe"] = (
            "The engine archive contains a file path outside its folder ({0}), so it was not unpacked. The archive was deleted.",
            "엔진 압축 파일에 폴더 밖을 가리키는 경로({0})가 있어 풀지 않았습니다. 압축 파일을 삭제했습니다."),
        ["engine.update.nocandidate"] = (
            "Could not find a usable latest engine build on GitHub. Try again in a little while.",
            "최신 엔진 빌드를 찾지 못했습니다. 잠시 뒤 다시 시도하세요."),

        // 번역 경로 후속
        ["popup.status.cut_context"] = (
            "⚠ Translation cut off. Raise Context length in Settings or split the text.",
            "⚠ 번역이 잘렸습니다. 컨텍스트 길이를 늘리거나 나눠서 번역하세요."),
        ["popup.status.cut_split"] = (
            "⚠ Translation cut off. Split the text and translate in parts.",
            "⚠ 번역이 잘렸습니다. 원문을 나눠서 번역하세요."),
        // 앱이 보낸 출력 상한에 닿은 경우 (컨텍스트가 원인이 아니라 컨텍스트 안내를 하지 않는다)
        ["popup.status.cut_cap"] = (
            "⚠ Translation cut off. Try Retranslate or split the text.",
            "⚠ 번역이 잘렸습니다. '다시 번역'을 누르거나 나눠서 번역하세요."),
        ["popup.status.cut_server"] = (
            "⚠ Translation cut off. Check the server's maximum output setting.",
            "⚠ 번역이 잘렸습니다. 서버의 최대 출력 설정을 확인하세요."),
        ["popup.status.interrupted"] = (
            "⚠ The response may have been cut off. Try Retranslate.",
            "⚠ 응답이 도중에 끊겼을 수 있습니다. '다시 번역'을 눌러 보세요."),
    };
}
