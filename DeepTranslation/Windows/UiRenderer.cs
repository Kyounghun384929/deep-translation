using System.Globalization;
using System.IO;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using DeepTranslation.Models;
using DeepTranslation.Services;
using Microsoft.Win32.SafeHandles;

namespace DeepTranslation.Windows;

/// <summary>
/// 개발용 화면 렌더: DeepTranslation.exe --render-ui &lt;출력 폴더&gt;. 설정 창과 번역 팝업의 여러 상태를 PNG로 그린다.
/// 사용자 PC의 settings.json·모델 폴더·시작 프로그램 등록은 읽지도 쓰지도 않는다.
///  - 설정: 메모리의 App.Settings 객체만 바꾼다. Save()는 AppSettings.SaveDisabled로 막는다 (Load는 부르지 않는다).
///  - 모델 폴더: ModelCatalog.ModelsDirOverride로 %TEMP% 아래 임시 폴더를 쓴다. 가짜 모델은 sparse 파일이라 디스크를 거의 쓰지 않는다. 끝나면 지운다.
///  - 창: Show()하지 않는다. 창 내용(Content)을 창의 클라이언트 크기로 배치한 뒤 RenderTargetBitmap으로 그린다 (화면에 창이 생기지 않는다).
/// 엔진 카드는 EmbeddedEngine·OllamaEngine을 그대로 쓰므로 이 PC의 엔진 폴더(%LOCALAPPDATA%\DeepTranslation의 llama·ollama) 존재 여부와
/// 스마트 앱 컨트롤 레지스트리 값(HKLM, 읽기만)을 읽는다. 그 카드의 내용은 이 PC 상태에 따라 달라진다.
/// </summary>
internal static class UiRenderer
{
    private const string Flag = "--render-ui";

    private static readonly (string Lang, string Theme)[] Variants =
        { ("ko", "light"), ("ko", "dark"), ("en", "light"), ("en", "dark") };

    // 전체 페이지·최소 크기 같은 보조 장면은 두 조합만 그린다 (한국어 라이트, 영어 다크)
    private static bool IsMain(string lang, string theme) => (lang, theme) is ("ko", "light") or ("en", "dark");

    /// <summary>렌더 요청인지. '-'나 '/'로 시작하고 render로 시작하는 인자는 오타여도 렌더 분기로 보낸다 (정상 시작으로 떨어지지 않게).</summary>
    public static bool IsRequested(string[] args) => args.Any(a =>
        a.Length > 1 && (a[0] == '-' || a[0] == '/')
        && a.TrimStart('-', '/').StartsWith("render", StringComparison.OrdinalIgnoreCase));

    /// <summary>모든 장면을 그린다. 종료 코드: 0 성공, 1 렌더 실패, 2 인자 오류. 예외를 밖으로 던지지 않는다.</summary>
    public static int RenderAll(string[] args)
    {
        int idx = Array.IndexOf(args, Flag);
        if (idx < 0 || idx + 1 >= args.Length || args[idx + 1].StartsWith('-')) return 2;
        string outDir;
        try
        {
            outDir = Path.GetFullPath(args[idx + 1]);
            Directory.CreateDirectory(outDir);
        }
        catch
        {
            return 2;
        }

        var log = new StringBuilder();
        int code = 0;
        try
        {
            using var session = new Session(log);
            RenderSettingsScenes(session, outDir);
            RenderPopupScenes(session, outDir); // 팝업은 가짜 모델 파일을 모두 지운 뒤 마지막에 그린다
            log.AppendLine("render done");
        }
        catch (Exception ex)
        {
            log.AppendLine("RENDER FAILED: " + ex);
            code = 1;
        }
        try { File.WriteAllText(Path.Combine(outDir, "render.log"), log.ToString()); } catch { }
        return code;
    }

    /// <summary>
    /// 자체 검사용 렌더 스모크: 첫 실행 화면(받은 모델 없음, 한국어 라이트) 한 장을 dir에 그린다.
    /// PNG가 만들어졌는지와, [다운로드]·진행 문구가 스크롤 없이 보이는지를 돌려준다. 설정·모델 폴더·언어는 끝나면 되돌린다.
    /// </summary>
    internal static (bool Png, bool DownloadVisible) SmokeFirstRun(string dir)
    {
        using var session = new Session(new StringBuilder());
        session.Prepare("ko", "light");
        session.Files();
        var w = new SettingsWindow(0);
        string path = Path.Combine(dir, "render-smoke.png");
        Snap((FrameworkElement)w.Content, ClientSize(760, 600), path);
        bool visible = Within(w.DownloadButton, w.EnginePage) == "visible" && Within(w.DownloadStatus, w.EnginePage) == "visible";
        return (File.Exists(path) && new FileInfo(path).Length > 0, visible);
    }

    // 창 크기(Width·Height)는 제목 표시줄·테두리를 포함한다. 실제로 보이는 클라이언트 영역 크기로 그린다.
    private static Size ClientSize(double width, double height)
    {
        var frame = NonClientFrame();
        return new Size(width - frame.Left - frame.Right, height - frame.Top - frame.Bottom);
    }

    // ---- 설정 창 ----

    private static void RenderSettingsScenes(Session s, string outDir)
    {
        s.Log($"settings non-client frame (96 DPI): {NonClientFrame()} (클라이언트 = 창 크기 - 이 값)");
        var normal = ClientSize(760, 600);
        var min = ClientSize(660, 460);

        const string mt18 = "Hy-MT3-1.8B-Q4_K_M.gguf", qwen35 = "Qwen3.5-4B-Q4_K_M.gguf";
        long FileSize(string file) => ModelCatalog.All.First(m => m.FileName == file).SizeBytes;

        foreach (var (lang, theme) in Variants)
        {
            string v = $"{lang}-{theme}";
            bool main = IsMain(lang, theme);

            // 1. 첫 실행: 받은 모델 없음 (목록이 펼쳐진다)
            s.Prepare(lang, theme);
            s.Files();
            SnapSettings(s, outDir, $"01-engine-firstrun-{v}", 0, normal, full: main, checkDownload: true);
            if (main)
            {
                SnapSettings(s, outDir, $"01-engine-firstrun-min-{v}", 0, min, checkDownload: true);
                // 첫 실행에서 [다운로드]를 누른 직후: 목록은 펼친 채, 진행 막대·진행 문구·[취소]가 보여야 한다 (Download_Click과 같은 표시)
                SnapSettings(s, outDir, $"01c-engine-downloading-{v}", 0, normal, checkDownload: true, arrange: w =>
                {
                    w.ModelList.IsEnabled = false;
                    w.DownloadBar.Visibility = Visibility.Visible;
                    w.DownloadBar.Value = 35;
                    w.DownloadButton.Content = UiText.Get("download.cancel");
                    w.DeleteModelButton.Visibility = Visibility.Collapsed;
                    w.DownloadStatus.Text = "915 / 2614 MB (35%)";
                });
            }

            // 2. 일반: 두 모델을 받았고 그중 하나를 선택 (목록은 접힌다). 보조 장면으로 목록을 펼친 모습도 그린다
            s.Prepare(lang, theme, c => c.EmbeddedModelId = "hy-mt3-1.8b");
            s.Files((mt18, FileSize(mt18)), (qwen35, FileSize(qwen35)));
            SnapSettings(s, outDir, $"02-engine-normal-{v}", 0, normal);
            if (main)
            {
                SnapSettings(s, outDir, $"02-engine-normal-open-{v}", 0, normal, arrange: w => w.ModelToggle.IsChecked = true);
                // 엔진 다운로드 중: 엔진 카드의 진행 막대 옆 버튼 (EngineDownload_Click과 같은 표시)
                SnapSettings(s, outDir, $"02d-engine-binary-downloading-{v}", 0, normal, arrange: w =>
                {
                    w.EngineDownloadBar.Visibility = Visibility.Visible;
                    w.EngineDownloadBar.Value = 60;
                    w.EngineDownloadButton.Content = UiText.Get("download.cancel");
                    w.EngineStatus.Text = "41 / 68 MB (60%)";
                });
                // '내 GGUF 파일'을 골랐지만 파일은 아직 고르지 않음
                s.Prepare(lang, theme, c => c.EmbeddedModelId = ModelCatalog.CustomId);
                SnapSettings(s, outDir, $"02c-engine-custom-{v}", 0, normal);
            }

            // 3. 중단된 다운로드: Hy-MT3 7B의 .part (약 1.9 GB). 다른 모델 하나는 받아 둔 상태
            s.Prepare(lang, theme, c => c.EmbeddedModelId = "hy-mt3-7b");
            s.Files((mt18, FileSize(mt18)), ("Hy-MT3-7B-Q4_K_M.gguf.part", 2_000_000_000));
            SnapSettings(s, outDir, $"03-engine-partial-{v}", 0, normal, full: main, checkDownload: true);

            // 4. 목록에서 빠진 모델(EXAONE, HyperCLOVA X도 같은 안내)에서 옮겨진 설정 + 옛 모델 파일 두 개. 받은 카탈로그 모델은 없다
            //    (EXAONE 파일 크기는 화면 확인용 임의 값이다)
            s.Prepare(lang, theme, c => { c.EmbeddedModelId = "hy-mt3-1.8b"; c.ReplacedModelId = "exaone-3.5-2.4b"; });
            s.Files(("Hy-MT2-1.8B-Q4_K_M.gguf", 1_133_080_448), ("EXAONE-3.5-2.4B-Instruct-Q4_K_M.gguf", 1_600_000_000));
            SnapSettings(s, outDir, $"04-engine-removed-{v}", 0, normal, full: main, checkDownload: true);

            // 4b. 교체(Hy-MT2 1.8B → Hy-MT3 1.8B) 안내: 문구 비교용
            if (theme == "light")
            {
                s.Prepare(lang, theme, c => { c.EmbeddedModelId = "hy-mt3-1.8b"; c.ReplacedModelId = "hy-mt2-1.8b"; });
                SnapSettings(s, outDir, $"04b-engine-replaced-{v}", 0, normal, checkDownload: true);
            }

            // 5. 번역·단축키·일반 탭
            s.Prepare(lang, theme, c => c.Glossary = "LLM = 대규모 언어 모델\nGGUF = GGUF\nprompt = 프롬프트");
            s.Files();
            SnapSettings(s, outDir, $"05-translation-{v}", 1, normal);
            SnapSettings(s, outDir, $"06-hotkey-{v}", 2, normal);
            SnapSettings(s, outDir, $"07-general-{v}", 3, normal);

            // 8. 외부 서버 (창을 띄우지 않으므로 Loaded의 서버 조회는 일어나지 않는다)
            if (main)
            {
                s.Prepare(lang, theme, c => c.EngineMode = "LmStudio");
                SnapSettings(s, outDir, $"08-engine-server-{v}", 0, normal);
            }
        }
    }

    private static void SnapSettings(Session s, string outDir, string name, int tab, Size size,
        bool full = false, bool checkDownload = false, Action<SettingsWindow>? arrange = null)
    {
        var w = new SettingsWindow(tab);
        arrange?.Invoke(w);
        var root = (FrameworkElement)w.Content;
        Snap(root, size, Path.Combine(outDir, name + ".png"));
        string info = $"{name}.png {size.Width:0}x{size.Height:0}";

        if (checkDownload)
        {
            // [다운로드]·진행 막대·진행 문구·교체 안내가 첫 화면(스크롤 없이 보이는 영역) 안에 있는지
            var sv = w.EnginePage;
            info += $" download-button={Within(w.DownloadButton, sv)} progress={Within(w.DownloadBar, sv)}"
                    + $" status={Within(w.DownloadStatus, sv)} notice={Within(w.ReplacedNotice, sv)}"
                    + $" list-top={Top(w.ModelList, sv):0} list-bottom={Bottom(w.ModelList, sv):0} viewport={sv.ViewportHeight:0}";
        }
        s.Log(info);

        // 전체 페이지: 스크롤 없이 다 보이도록 높이를 늘려 다시 그린다 (스크롤 막대가 사라지면 줄바꿈이 바뀌므로 두 번까지 맞춘다)
        if (full && w.EnginePage.ExtentHeight > w.EnginePage.ViewportHeight)
        {
            var tall = size;
            for (int i = 0; i < 2 && w.EnginePage.ExtentHeight > w.EnginePage.ViewportHeight; i++)
            {
                tall = new Size(size.Width, tall.Height + w.EnginePage.ExtentHeight - w.EnginePage.ViewportHeight);
                Snap(root, tall, Path.Combine(outDir, name + "-full.png"));
            }
            s.Log($"{name}-full.png {tall.Width:0}x{tall.Height:0}");
        }
    }

    private static double Top(FrameworkElement e, ScrollViewer sv) =>
        e.ActualHeight <= 0 ? 0 : e.TransformToAncestor(sv).Transform(new Point(0, 0)).Y;

    // 요소의 아래 끝이 스크롤 영역의 첫 화면 안에 있는지 (Collapsed면 n/a)
    private static string Within(FrameworkElement e, ScrollViewer sv) =>
        e.Visibility != Visibility.Visible || e.ActualHeight <= 0 ? "n/a"
        : Bottom(e, sv) <= sv.ViewportHeight ? "visible" : "BELOW-FOLD";

    private static double Bottom(FrameworkElement e, ScrollViewer sv) =>
        e.ActualHeight <= 0 ? 0 : e.TransformToAncestor(sv).Transform(new Point(0, e.ActualHeight)).Y;

    // ---- 번역 팝업 ----

    private static void RenderPopupScenes(Session s, string outDir)
    {
        s.Files(); // 받은 모델이 없어야 혹시 번역이 시작되어도 엔진을 띄우지 않고 "모델 없음"으로 끝난다
        var size = new Size(460, 380); // WindowStyle=None + WindowChrome: 창 전체가 클라이언트 영역
        foreach (var (lang, theme) in Variants)
        {
            string v = $"{lang}-{theme}";
            foreach (string state in new[] { "empty", "result", "error", "nomodel" })
            {
                s.Prepare(lang, theme);
                SnapPopup(s, outDir, $"10-popup-{state}-{v}", state, size);
            }
            if (IsMain(lang, theme))
            {
                s.Prepare(lang, theme);
                SnapPopup(s, outDir, $"10-popup-result-min-{v}", "result", new Size(360, 280));
            }

            // 불완전한 결과(잘림·끊김)의 경고 장면. 기본 폭(460)은 네 조합 모두, 최소 폭과 복사 직후는 두 조합만 그린다
            foreach (string state in WarningStates)
            {
                Action<AppSettings>? configure = state == "cut-server" ? c => c.EngineMode = "LmStudio" : null;
                s.Prepare(lang, theme, configure);
                SnapPopup(s, outDir, $"11-popup-{state}-{v}", state, size);
                if (!IsMain(lang, theme)) continue;

                s.Prepare(lang, theme, configure);
                SnapPopup(s, outDir, $"11-popup-{state}-min-{v}", state, new Size(360, 280));
                if (state is "cut-context" or "interrupted")
                {
                    s.Prepare(lang, theme, configure);
                    SnapPopup(s, outDir, $"11-popup-{state}-copied-{v}", state, size, copied: true);
                }
            }
        }
    }

    // 경고 장면: llama.cpp에서 컨텍스트가 원인인 잘림, 앱이 보낸 출력 상한이 원인인 잘림, 끊김, 외부 서버의 잘림
    private static readonly string[] WarningStates = { "cut-context", "cut-cap", "interrupted", "cut-server" };

    // 장면의 입력(서버 종류·원문 토큰·컨텍스트)을 실제 판단 함수에 넣어 경고 문구를 얻는다 — 화면의 문구를 손으로 고르지 않는다
    private static TranslationService.Result WarningResult(string state, string translation)
    {
        int ctx = App.Settings.ContextSize;
        const string model = "qwen/qwen3-4b-2507";
        var (end, server, sourceTokens) = state switch
        {
            // 긴 원문(2000 토큰 추정): 프롬프트 + 상한이 컨텍스트(8192)보다 커서 컨텍스트가 먼저 찰 수 있다
            "cut-context" => (TranslationEnd.TruncatedByLimit, TranslationService.ServerKind.LlamaCpp, 2000),
            // 짧은 원문: 상한(4T+256)에 먼저 닿는다
            "cut-cap" => (TranslationEnd.TruncatedByLimit, TranslationService.ServerKind.LlamaCpp,
                LanguageMaps.EstimateTokens(PopupSource)),
            "interrupted" => (TranslationEnd.Interrupted, TranslationService.ServerKind.LlamaCpp, 2000),
            _ => (TranslationEnd.TruncatedByLimit, TranslationService.ServerKind.External, 2000), // cut-server
        };
        // 앱이 상한을 보내는 쪽은 내장 카탈로그 모델뿐이다 (외부 서버는 보내지 않는다)
        int? sentCap = server == TranslationService.ServerKind.External ? null : TranslationService.OutputCap(sourceTokens);
        var outcome = end == TranslationEnd.TruncatedByLimit ? new StreamOutcome("length", true, 0) : new StreamOutcome(null, false, 0);
        string? key = TranslationService.IncompleteStatusKey(end, server, sentCap, sourceTokens, ctx);
        return new TranslationService.Result(model, App.Settings.TargetLanguage, translation, Outcome: outcome, IncompleteKey: key);
    }

    private const string PopupSource = "Local LLMs make private, offline translation possible.";

    private static void SnapPopup(Session s, string outDir, string name, string state, Size size, bool copied = false)
    {
        var w = new TranslationWindow();
        // 원문을 넣으면 TextChanged가 900ms 뒤 실제 번역을 시작하는 타이머를 켠다. 렌더에서는 바로 끈다.
        // 필드를 찾지 못하면(이름 변경) 번역 시작을 막을 수 없으므로 그리지 않고 실패한다.
        var debounce = typeof(TranslationWindow).GetField("_debounce", BindingFlags.NonPublic | BindingFlags.Instance)?
                           .GetValue(w) as DispatcherTimer
                       ?? throw new InvalidOperationException("TranslationWindow._debounce not found — refusing to set source text");
        try
        {
            const string source = PopupSource;
            string? warningKey = null;
            switch (state)
            {
                case "cut-context" or "cut-cap" or "interrupted" or "cut-server":
                {
                    w.SourceBox.Text = source;
                    // 번역문은 도중에 끊긴 모습으로 둔다. 상태줄·번역문·복사 단추는 실제 결과 반영 경로(ApplyResult)로 만든다
                    var result = WarningResult(state, "로컬 LLM을 쓰면 개인 정보를 지키면서 오프라인으로 번역");
                    warningKey = result.IncompleteKey;
                    w.ApplyResult(result, 3.2);
                    if (copied) w.ShowCopiedNotice(); // 클립보드는 건드리지 않고 복사 직후의 상태줄만 만든다
                    break;
                }
                case "result":
                    w.SourceBox.Text = source;
                    w.OutputBox.Text = "로컬 LLM을 쓰면 개인 정보를 지키면서 오프라인으로 번역할 수 있습니다.";
                    w.CopyButton.IsEnabled = true;
                    SetStatus(w, UiText.Format("popup.status.done", 1.4, w.OutputBox.Text.Length, ""), "SubTextBrush");
                    w.ModelLabel.Text = "Qwen3.5 4B";
                    break;
                case "error":
                    w.SourceBox.Text = source;
                    // 엔진 시작 실패 안내 + 로그 끝부분 (로그 줄은 화면 확인용 예시)
                    w.OutputBox.Text = UiText.Get("engine.err.start") + "\n\n" + UiText.Format("engine.log.tail", "llama-server.log")
                                       + "\nllama_model_load: error loading model: failed to allocate buffer"
                                       + "\nmain: exiting due to model loading error";
                    w.OutputBox.SetResourceReference(Control.ForegroundProperty, "ErrorBrush");
                    SetStatus(w, UiText.Get("popup.status.err_engine"), "ErrorBrush");
                    break;
                case "nomodel":
                    w.SourceBox.Text = source;
                    w.OutputBox.Text = UiText.Format("err.model_not_downloaded", "Qwen3.5 4B");
                    w.OutputBox.SetResourceReference(Control.ForegroundProperty, "SubTextBrush");
                    SetStatus(w, UiText.Get("popup.status.need_model"), "SubTextBrush");
                    break;
            }
            debounce.Stop();
            Snap((FrameworkElement)w.Content, size, Path.Combine(outDir, name + ".png"));
            string info = $"{name}.png {size.Width:0}x{size.Height:0}";
            if (warningKey != null)
            {
                info += " " + StatusMetrics(w, size);
                // 복사 직후 장면: 확인 문구가 떠 있고, 복귀 함수를 부르면 경고가 돌아와야 한다 (타이머는 렌더에서 돌지 않으므로 직접 부른다)
                if (copied)
                {
                    bool showsCopied = w.StatusText.Text == UiText.Get("popup.status.copied");
                    w.EndCopiedNotice();
                    info += $" copied-shown={showsCopied} warning-restored={w.StatusText.Text == UiText.Get(warningKey)}"
                            + $" translation-kept={w.OutputBox.Text.Length > 0}";
                }
            }
            s.Log(info);
        }
        finally
        {
            debounce.Stop();
        }
    }

    // 상태줄이 말줄임으로 잘렸는지(한 줄 글자 폭 > 실제 폭), 폭·높이, 창 아래로 넘치지 않는지를 숫자로 남긴다 (그림을 눈으로 보는 것과 별개의 확인)
    private static string StatusMetrics(TranslationWindow w, Size size)
    {
        var t = w.StatusText;
        var formatted = new FormattedText(t.Text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface(t.FontFamily, t.FontStyle, t.FontWeight, t.FontStretch), t.FontSize, Brushes.Black, 1.0);
        double oneLine = formatted.WidthIncludingTrailingWhitespace;
        bool trimmed = t.TextWrapping == TextWrapping.NoWrap && oneLine > t.ActualWidth + 0.5;
        double bottom = t.TransformToAncestor((Visual)w.Content).Transform(new Point(0, t.ActualHeight)).Y;
        double lines = formatted.Height > 0 ? t.ActualHeight / formatted.Height : 0;
        return $"status[width={t.ActualWidth:0} one-line-width={oneLine:0} lines={lines:0.#} height={t.ActualHeight:0} trimmed={trimmed} wrap={t.TextWrapping} bottom={bottom:0}/{size.Height:0}]"
               + $" output-box-height={w.OutputBox.ActualHeight:0}";
    }

    private static void SetStatus(TranslationWindow w, string text, string brushKey)
    {
        w.StatusText.Text = text;
        w.StatusText.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
    }

    // ---- 공통 ----

    /// <summary>root를 size로 배치하고 창 배경(BgBrush) 위에 그려 PNG로 저장한다.</summary>
    private static void Snap(FrameworkElement root, Size size, string path)
    {
        // 배치 → 지연된 바인딩(ElementName 등) 처리 → 다시 배치. 디스패처는 Loaded 우선순위까지만 돌린다
        // (Background 우선순위의 타이머는 이 사이에 실행되지 않는다).
        for (int i = 0; i < 3; i++)
        {
            root.Measure(size);
            root.Arrange(new Rect(size));
            root.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(DispatcherPriority.Loaded, new Action(() => { }));
        }

        var rtb = new RenderTargetBitmap((int)Math.Ceiling(size.Width), (int)Math.Ceiling(size.Height), 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var dc = background.RenderOpen())
            dc.DrawRectangle((Brush)Application.Current.Resources["BgBrush"], null, new Rect(size));
        rtb.Render(background);
        rtb.Render(root);

        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        encoder.Save(fs);
    }

    /// <summary>
    /// 렌더 중에만 유효한 상태: 메모리 설정, 임시 모델 폴더, 저장 차단. Dispose에서 모두 되돌리고 임시 폴더를 지운다.
    /// </summary>
    private sealed class Session : IDisposable
    {
        private readonly StringBuilder _log;
        private readonly AppSettings _backup = new();
        private readonly string _savedLang = UiText.Lang;
        private readonly string _dir = Path.Combine(Path.GetTempPath(), $"dt-render-{Guid.NewGuid():N}");

        public Session(StringBuilder log)
        {
            _log = log;
            CopySettings(App.Settings, _backup);
            AppSettings.SaveDisabled = true;
            Directory.CreateDirectory(_dir);
            ModelCatalog.ModelsDirOverride = _dir;
            Log("models dir override: %TEMP%\\" + Path.GetFileName(_dir));
        }

        public void Log(string line) => _log.AppendLine(line);

        /// <summary>설정을 기본값으로 되돌린 뒤 언어·테마와 장면별 값을 넣는다 (메모리에서만). 팔레트도 이 테마로 바꾼다.</summary>
        public void Prepare(string lang, string theme, Action<AppSettings>? configure = null)
        {
            var s = App.Settings;
            CopySettings(new AppSettings(), s);
            s.UiLanguage = lang;
            s.Theme = theme == "dark" ? "Dark" : "Light"; // "System"은 레지스트리를 읽으므로 쓰지 않는다
            configure?.Invoke(s);
            UiText.Lang = lang;
            ThemeManager.Apply(s);
        }

        /// <summary>임시 모델 폴더를 비우고 주어진 (파일 이름, 크기)의 sparse 파일을 만든다.</summary>
        public void Files(params (string Name, long Size)[] files)
        {
            foreach (string f in Directory.GetFiles(_dir)) File.Delete(f);
            foreach (var (name, size) in files) CreateSparseFile(Path.Combine(_dir, name), size);
        }

        public void Dispose()
        {
            ModelCatalog.ModelsDirOverride = null;
            CopySettings(_backup, App.Settings);
            AppSettings.SaveDisabled = false;
            UiText.Lang = _savedLang;
            try { Directory.Delete(_dir, recursive: true); }
            catch (Exception ex) { Log("temp cleanup failed: " + ex.Message); }
        }
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetricsForDpi(int index, uint dpi);

    /// <summary>
    /// 표준 창(크기 조절 가능, 제목 표시줄)의 비클라이언트 두께를 96 DPI 논리 단위로 구한다.
    /// Windows 10·11은 크기 조절 테두리에 패딩(SM_CXPADDEDBORDER)이 더해지는데, SystemParameters 값에는 이 패딩이 빠져 있다.
    /// </summary>
    private static Thickness NonClientFrame()
    {
        const int SmCyCaption = 4, SmCxSizeFrame = 32, SmCySizeFrame = 33, SmCxPaddedBorder = 92;
        try
        {
            int pad = GetSystemMetricsForDpi(SmCxPaddedBorder, 96);
            int side = GetSystemMetricsForDpi(SmCxSizeFrame, 96) + pad;
            int bottom = GetSystemMetricsForDpi(SmCySizeFrame, 96) + pad;
            return new Thickness(side, GetSystemMetricsForDpi(SmCyCaption, 96) + bottom, side, bottom);
        }
        catch (EntryPointNotFoundException)
        {
            return SystemParameters.WindowNonClientFrameThickness; // Windows 10 1607 이전
        }
    }

    private static void CopySettings(AppSettings from, AppSettings to)
    {
        foreach (var p in typeof(AppSettings).GetProperties(BindingFlags.Public | BindingFlags.Instance))
            if (p.CanRead && p.CanWrite) p.SetValue(to, p.GetValue(from));
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle device, uint ioControlCode, IntPtr inBuffer, uint inSize,
        IntPtr outBuffer, uint outSize, out uint bytesReturned, IntPtr overlapped);

    private const uint FsctlSetSparse = 0x000900C4;

    // 크기만 맞는 빈 파일. sparse로 표시해 실제 디스크 공간을 쓰지 않는다 (표시 실패면 공간을 쓰지 않도록 멈춘다)
    private static void CreateSparseFile(string path, long length)
    {
        using var fs = new FileStream(path, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None);
        if (!DeviceIoControl(fs.SafeFileHandle, FsctlSetSparse, IntPtr.Zero, 0, IntPtr.Zero, 0, out _, IntPtr.Zero))
            throw new IOException($"cannot mark fixture file sparse (Win32 error {Marshal.GetLastWin32Error()})");
        fs.SetLength(length);
    }
}
