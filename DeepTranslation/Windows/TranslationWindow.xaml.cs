using System.Diagnostics;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using DeepTranslation.Services;
using WinForms = System.Windows.Forms;

namespace DeepTranslation.Windows;

public partial class TranslationWindow : Window
{
    private readonly TranslationService _service = new();
    private readonly DispatcherTimer _debounce;
    private CancellationTokenSource? _cts;
    private bool _suppressTextChanged;
    private bool _suppressTargetChanged;
    private bool _holdOpen;     // 설정 창이 떠 있는 동안 포커스를 잃어도 닫지 않음
    private bool _forceClosing;
    private InFlightState _inFlight;         // 진행 중인 LLM 요청 (중복 재시작 방지) — 취소하는 곳에서 함께 지운다
    private bool _statusIsIdle = true;       // 상태 표시줄이 기본 단축키 안내 상태인지
    private bool _outputIsError;             // 출력창에 번역문 대신 오류·안내가 표시 중인지
    private string? _warningStatus;          // 지금 상태줄이 경고(잘림·끊김)이면 그 문구
    private string? _warnBeforeCopy;         // 복사 확인 문구가 잠깐 가린 경고 — 복귀를 기다리는 동안만 값이 있다
    private DispatcherTimer? _copyNoticeTimer;
    internal static double CopyNoticeSeconds { get; set; } = 2.5; // 자체 검사가 짧게 줄여 쓴다

    public TranslationWindow()
    {
        InitializeComponent();

        _suppressTargetChanged = true;
        foreach (var _ in LanguageMaps.TargetChoices) TargetCombo.Items.Add("");
        TargetCombo.SelectedIndex = Math.Max(0, Array.IndexOf(LanguageMaps.TargetChoices, App.Settings.TargetLanguage));
        _suppressTargetChanged = false;

        CopyButton.IsEnabled = false;
        ApplyLanguage();

        _debounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        _debounce.Tick += (s, e) =>
        {
            _debounce.Stop();
            _ = TranslateAsync();
        };
    }

    /// <summary>현재 UI 언어에 맞게 라벨·툴팁·접근성 이름·대상 언어 목록을 갱신한다.</summary>
    public void ApplyLanguage()
    {
        UiText.Apply(this);

        _suppressTargetChanged = true;
        int sel = TargetCombo.SelectedIndex;
        for (int i = 0; i < LanguageMaps.TargetChoices.Length; i++)
            TargetCombo.Items[i] = LanguageName(LanguageMaps.TargetChoices[i]);
        TargetCombo.SelectedIndex = sel >= 0 ? sel : 0;
        _suppressTargetChanged = false;

        if (_statusIsIdle) SetStatus(IdleStatusText(), error: false, isIdle: true);
    }

    private static string LanguageName(string koreanName) =>
        UiText.Lang == "ko" ? koreanName : LanguageMaps.ToEnglish(koreanName);

    private static string IdleStatusText() =>
        UiText.Format(App.IsExtraDoublePress ? "popup.idle.double" : "popup.idle.single", App.HotkeyPromptKey);

    /// <summary>설정 창 등 다른 경로로 바뀐 대상 언어를 콤보박스에 반영한다.</summary>
    private void SyncTargetCombo()
    {
        int targetIdx = Math.Max(0, Array.IndexOf(LanguageMaps.TargetChoices, App.Settings.TargetLanguage));
        if (TargetCombo.SelectedIndex == targetIdx) return;
        _suppressTargetChanged = true;
        TargetCombo.SelectedIndex = targetIdx;
        _suppressTargetChanged = false;
    }

    /// <summary>실제 번역된 언어를 드롭다운에 보여준다 (설정값은 바꾸지 않음 — 다음 번역 시 SyncTargetCombo가 되돌린다).</summary>
    private void ShowEffectiveTarget(string display)
    {
        int idx = Array.IndexOf(LanguageMaps.TargetChoices, display);
        if (idx < 0 || TargetCombo.SelectedIndex == idx) return;
        _suppressTargetChanged = true;
        TargetCombo.SelectedIndex = idx;
        _suppressTargetChanged = false;
    }

    /// <summary>단축키로 호출 — 원문을 채우고 즉시 번역한다.</summary>
    public void ShowAndTranslate(string text)
    {
        _suppressTextChanged = true;
        SourceBox.Text = text;
        _suppressTextChanged = false;
        _debounce.Stop();
        Reposition();
        ShowActivateTop();
        _ = TranslateAsync(promptForModel: true);
    }

    /// <summary>트레이 메뉴에서 호출 — 직접 입력용으로 창만 연다.</summary>
    public void ShowManual()
    {
        if (!IsVisible) Reposition();
        ShowActivateTop();
        SourceBox.Focus();
    }

    /// <summary>단축키를 눌렀지만 복사된 텍스트가 없을 때 — 이전 클립보드를 번역하지 않고 안내만 띄운다.</summary>
    public void ShowNoSelection()
    {
        CancelInFlight();
        _debounce.Stop();
        ShowManual();
        SetStatus(UiText.Get("popup.status.no_selection"), error: true);
    }

    private void ShowActivateTop()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
    }

    /// <summary>마우스 커서가 있는 모니터의 작업 영역 안에 창을 배치한다.</summary>
    private void Reposition()
    {
        var p = WinForms.Cursor.Position;
        var area = WinForms.Screen.FromPoint(p).WorkingArea;
        var dpi = VisualTreeHelper.GetDpi(this);
        double w = Width * dpi.DpiScaleX;
        double h = Height * dpi.DpiScaleY;

        double left, top;
        if (App.Settings.PopupNearCursor)
        {
            left = p.X + 18;
            top = p.Y + 18;
        }
        else
        {
            left = area.Left + (area.Width - w) / 2;
            top = area.Top + (area.Height - h) / 2;
        }

        if (left + w > area.Right - 8) left = area.Right - w - 8;
        if (top + h > area.Bottom - 8) top = area.Bottom - h - 8;
        left = Math.Max(area.Left + 8, left);
        top = Math.Max(area.Top + 8, top);

        Left = left / dpi.DpiScaleX;
        Top = top / dpi.DpiScaleY;
    }

    private async Task TranslateAsync(bool force = false, bool promptForModel = false)
    {
        string text = SourceBox.Text.Trim();
        string signature = string.Join((char)31,
            App.Settings.ServerUrl, App.Settings.Model, App.Settings.TargetLanguage,
            App.Settings.EngineMode, App.Settings.EmbeddedModelId, App.Settings.CustomModelPath,
            App.Settings.Glossary, App.Settings.Temperature, text);

        // 내장 엔진은 컨텍스트가 고정이라 긴 원문은 잘리거나 실패한다 — 보내기 전에 대략 추정해 안내한다
        int tokens = 0, limit = int.MaxValue;
        if (App.Settings.EngineMode == "Embedded")
        {
            tokens = LanguageMaps.EstimateTokens(text);
            limit = LanguageMaps.MaxSourceTokens(App.Settings.ContextSize);
        }

        // 같은 내용의 요청이 이미 진행 중이면 재시작하지 않는다 (불필요한 LLM 재호출 방지)
        var (plan, next) = PlanRequest(_inFlight, force, signature, text, tokens, limit);
        if (plan == RequestPlan.SkipDuplicate) return;

        CancelInFlight();
        var cts = _cts = new CancellationTokenSource();
        _inFlight = next; // 검증을 통과한 요청만 진행 중으로 등록된다 (빈 원문·길이 초과면 비어 있다)

        ClearOutput();
        SetModelLabel("");
        SyncTargetCombo();

        if (plan == RequestPlan.Empty)
        {
            SetStatus(UiText.Get("popup.status.empty_source"), error: false);
            return;
        }

        if (plan == RequestPlan.TooLong)
        {
            SetStatus(UiText.Format("popup.status.too_long", tokens, limit), error: true);
            return;
        }

        SetStatus(UiText.Get("popup.status.translating"), error: false);
        var sw = Stopwatch.StartNew();
        bool openEngineSettings = false;

        try
        {
            var result = await _service.TranslateAsync(App.Settings, text,
                visible =>
                {
                    if (cts.IsCancellationRequested) return;
                    SetOutputTranslation(visible);
                    OutputBox.ScrollToEnd();
                },
                cts.Token,
                bypassCache: force, // "다시 번역"은 캐시를 무시하고 새로 생성한다
                onStatus: msg =>
                {
                    // 내장 엔진의 다운로드·로딩 진행 상태를 상태줄에 표시 (델타 처리와 같은 관례)
                    if (cts.IsCancellationRequested) return;
                    SetStatus(msg, error: false);
                });

            if (cts.IsCancellationRequested) return;

            ApplyResult(result, sw.Elapsed.TotalSeconds);
        }
        catch (OperationCanceledException)
        {
            // 새 번역 요청이나 창 닫힘으로 인한 취소 — 무시
        }
        catch (LmStudioException ex) when (ex.IsMissingModel)
        {
            if (cts.IsCancellationRequested) return;
            SetOutputNotice(ex.Message, isError: false);
            SetStatus(UiText.Get("popup.status.need_model"), error: false);
            openEngineSettings = true;
        }
        catch (LmStudioException ex) when (ex.IsEmptyOutput)
        {
            if (cts.IsCancellationRequested) return;
            SetOutputNotice(ex.Message, isError: true);
            SetStatus(UiText.Get("popup.status.err_empty"), error: true);
        }
        catch (LmStudioException ex)
        {
            if (cts.IsCancellationRequested) return;
            SetOutputNotice(ex.Message, isError: true);
            SetStatus(UiText.Get(App.Settings.EngineMode == "Embedded"
                ? "popup.status.err_engine"
                : "popup.status.err_server"), error: true);
        }
        catch (Exception ex)
        {
            if (cts.IsCancellationRequested) return;
            SetOutputNotice(ex.Message, isError: true);
            SetStatus(UiText.Get("popup.status.err_unexpected"), error: true);
        }
        finally
        {
            // 더 새로운 요청이 시작됐다면 그 요청의 진행 상태를 건드리지 않는다
            if (ReferenceEquals(_cts, cts)) _inFlight = default;
        }

        if (openEngineSettings && promptForModel && !cts.IsCancellationRequested && IsVisible)
        {
            bool prev = _holdOpen;
            _holdOpen = true;
            try { App.Instance.ShowSettingsDialog(this, initialTab: 0); }
            finally { _holdOpen = prev; }

            // 사용자가 모델을 다운로드했거나 외부 서버로 전환했으면 이어서 번역한다 (미완료면 재호출하지 않아 반복 방지)
            bool ready = App.Settings.EngineMode != "Embedded"
                         || ModelCatalog.Resolve(App.Settings) is { IsDownloaded: true };
            if (ready && IsVisible && SourceBox.Text.Trim().Length > 0)
            {
                _debounce.Stop();
                _ = TranslateAsync();
            }
        }
    }

    private void ClearOutput()
    {
        _outputIsError = false;
        OutputBox.Text = "";
        OutputBox.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        CopyButton.IsEnabled = false;
    }

    private void SetOutputTranslation(string text)
    {
        _outputIsError = false;
        OutputBox.Text = text;
        OutputBox.SetResourceReference(Control.ForegroundProperty, "TextBrush");
        CopyButton.IsEnabled = text.Length > 0;
    }

    private void SetOutputNotice(string message, bool isError)
    {
        _outputIsError = true;
        OutputBox.Text = message;
        OutputBox.SetResourceReference(Control.ForegroundProperty, isError ? "ErrorBrush" : "SubTextBrush");
        CopyButton.IsEnabled = false;
    }

    /// <summary>
    /// 번역 결과를 화면에 반영한다. 완전한 결과면 완료·캐시 상태를, 불완전한 결과(잘림·끊김)면 번역문은 그대로 두고 상태줄에 경고를 띄운다.
    /// 렌더 도구(UiRenderer)도 이 메서드로 경고 화면을 만든다.
    /// </summary>
    internal void ApplyResult(TranslationService.Result result, double elapsedSeconds)
    {
        SetOutputTranslation(result.Text);
        // 내장 모델은 내부 Id(사용자 GGUF는 해시 포함) 대신 표시 이름을 보여준다
        SetModelLabel(App.Settings.EngineMode == "Embedded"
            ? ModelCatalog.Resolve(App.Settings)?.DisplayName ?? result.Model
            : result.Model);
        ShowEffectiveTarget(result.TargetDisplay);
        // 한국어 원문이라 보조 언어로 번역된 경우 상태 표시줄에 알려준다
        string fallbackNote = result.TargetDisplay != App.Settings.TargetLanguage
            ? UiText.Format("popup.status.ko_fallback", LanguageName(result.TargetDisplay)) : "";
        if (result.End != TranslationEnd.Complete)
        {
            // 불완전한 결과: 번역문은 그대로 두고 상태줄에 주의를 띄운다 (오류가 아니므로 오류 색을 쓰지 않는다)
            SetStatus(UiText.Get(result.IncompleteKey ?? "popup.status.interrupted"), error: false, warn: true);
        }
        else
        {
            SetStatus(result.FromCache
                ? UiText.Format("popup.status.cached", fallbackNote)
                : UiText.Format("popup.status.done", elapsedSeconds, result.Text.Length, fallbackNote),
                error: false);
        }
    }

    // warn: 주의 수준 — 오류 색(빨강)이 아니라 호박색(WarnBrush)으로 보여 평소의 흐린 상태줄·오류와 구별한다
    private void SetStatus(string message, bool error, bool isIdle = false, bool warn = false)
    {
        // 어떤 새 상태든 복사 확인 문구의 복귀 예약을 취소한다 — 뒤늦게 낡은 경고가 새 상태를 덮어쓰지 않게 한다
        _copyNoticeTimer?.Stop();
        _warnBeforeCopy = null;
        _warningStatus = warn ? message : null;

        _statusIsIdle = isIdle;
        StatusText.Text = message;
        StatusText.ToolTip = string.IsNullOrEmpty(message) ? null : message;
        // 경고는 끝의 조치 문구("…나눠서 번역하세요")까지 읽혀야 하므로 말줄임 대신 줄바꿈한다. 그 밖의 상태는 한 줄 말줄임 그대로다.
        StatusText.TextWrapping = warn ? TextWrapping.Wrap : TextWrapping.NoWrap;
        StatusText.TextTrimming = warn ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        StatusText.SetResourceReference(TextBlock.ForegroundProperty, error ? "ErrorBrush" : warn ? "WarnBrush" : "SubTextBrush");
    }

    /// <summary>
    /// 복사 확인 문구를 보인다. 경고(잘림·끊김)가 떠 있던 결과는 확인 문구를 잠깐만 보이고 경고로 되돌린다 —
    /// 경고는 번역문이 불완전하다는 사실이라 복사했다고 사라지면 안 된다. 클립보드는 건드리지 않는다 (렌더 도구도 쓴다).
    /// </summary>
    internal void ShowCopiedNotice()
    {
        // 확인 문구가 떠 있는 동안 또 복사해도 원래 경고를 잃지 않는다
        string? warning = _warnBeforeCopy ?? _warningStatus;
        SetStatus(UiText.Get("popup.status.copied"), error: false);
        if (warning == null) return;

        _warnBeforeCopy = warning;
        _copyNoticeTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(CopyNoticeSeconds) };
        _copyNoticeTimer.Tick += (_, _) => EndCopiedNotice();
        _copyNoticeTimer.Start();
    }

    /// <summary>복사 확인 문구를 끝내고 가려 둔 경고를 되돌린다 (타이머가 부른다). 그 사이 다른 상태가 왔으면 아무것도 하지 않는다.</summary>
    internal void EndCopiedNotice()
    {
        string? warning = _warnBeforeCopy;
        if (warning == null) return;
        SetStatus(warning, error: false, warn: true);
    }

    /// <summary>진행 중인 번역을 취소하고 진행 중 표시도 함께 지운다 (취소된 요청의 finally는 _cts가 같을 때만 지운다).</summary>
    private void CancelInFlight()
    {
        _cts?.Cancel();
        _inFlight = default;
    }

    private void SetModelLabel(string text)
    {
        ModelLabel.Text = text;
        ModelLabel.ToolTip = string.IsNullOrEmpty(text) ? null : text;
    }

    private void TruncatedText_ToolTipOpening(object sender, ToolTipEventArgs e)
    {
        if (sender is TextBlock tb && !IsTextTrimmed(tb))
            e.Handled = true; // 말줄임으로 잘린 경우에만 전체 문구 툴팁을 띄운다
    }

    private static bool IsTextTrimmed(TextBlock tb)
    {
        if (string.IsNullOrEmpty(tb.Text) || tb.ActualWidth <= 0) return false;
        if (tb.TextWrapping != TextWrapping.NoWrap) return false; // 줄바꿈하는 경고는 잘리지 않으므로 툴팁이 필요 없다
        var formatted = new FormattedText(
            tb.Text,
            CultureInfo.CurrentCulture,
            tb.FlowDirection,
            new Typeface(tb.FontFamily, tb.FontStyle, tb.FontWeight, tb.FontStretch),
            tb.FontSize,
            tb.Foreground,
            VisualTreeHelper.GetDpi(tb).PixelsPerDip);
        return formatted.WidthIncludingTrailingWhitespace > tb.ActualWidth;
    }

    private void HideAndCancel()
    {
        CancelInFlight();
        _debounce.Stop();
        Hide();
    }

    public void ForceClose()
    {
        _forceClosing = true;
        Close();
    }

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_forceClosing)
        {
            e.Cancel = true; // X로 닫아도 프로세스는 살아있고 창만 숨긴다
            HideAndCancel();
            return;
        }
        base.OnClosing(e);
    }

    // ---- 이벤트 핸들러 ----

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void Close_Click(object sender, RoutedEventArgs e) => HideAndCancel();

    private void Retranslate_Click(object sender, RoutedEventArgs e)
    {
        _debounce.Stop();
        _ = TranslateAsync(force: true, promptForModel: true); // 캐시를 무시하고 새로 생성
    }

    private void Copy_Click(object sender, RoutedEventArgs e)
    {
        if (_outputIsError || OutputBox.Text.Length == 0) return;
        try
        {
            Clipboard.SetText(OutputBox.Text);
            ShowCopiedNotice();
        }
        catch
        {
            SetStatus(UiText.Get("popup.status.copy_failed"), error: true);
        }
    }

    private void Settings_Click(object sender, RoutedEventArgs e)
    {
        bool prev = _holdOpen;
        _holdOpen = true;
        try { App.Instance.ShowSettingsDialog(this); }
        finally { _holdOpen = prev; }
        // 용어집·온도·모델이 바뀌었을 수 있다 — 같은 조건이면 캐시로 즉시 끝난다
        if (SourceBox.Text.Trim().Length > 0) { _debounce.Stop(); _ = TranslateAsync(); }
    }

    private void SourceBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_suppressTextChanged) return;
        _debounce.Stop();
        _debounce.Start();
    }

    private void TargetCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressTargetChanged || TargetCombo.SelectedIndex < 0) return;
        string selected = LanguageMaps.TargetChoices[TargetCombo.SelectedIndex];
        if (App.Settings.TargetLanguage == selected) return;

        App.Settings.TargetLanguage = selected;
        App.Settings.Save();
        _debounce.Stop();
        _ = TranslateAsync();
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            HideAndCancel();
            e.Handled = true;
        }
        else if (e.Key == Key.Enter && Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            _debounce.Stop();
            _ = TranslateAsync(force: true, promptForModel: true); // 캐시를 무시하고 새로 생성
            e.Handled = true;
        }
    }

    private void Window_Deactivated(object? sender, EventArgs e)
    {
        if (_holdOpen || PinToggle.IsChecked == true || !App.Settings.CloseOnFocusLoss) return;
        HideAndCancel();
    }

    // ---- 요청 진행 상태 (순수 함수 — 자체 검사에서 시험한다) ----

    /// <summary>진행 중인 번역 요청의 표지. Signature는 같은 내용의 요청인지 가르는 식별자다.</summary>
    internal readonly record struct InFlightState(bool Active, string Signature);

    internal enum RequestPlan
    {
        /// <summary>같은 내용의 요청이 이미 진행 중이다. 이전 요청을 취소하지 않고 그대로 둔다.</summary>
        SkipDuplicate,
        /// <summary>원문이 비어 있다. 이전 요청은 취소하고 새 요청은 시작하지 않는다.</summary>
        Empty,
        /// <summary>원문이 너무 길다. 이전 요청은 취소하고 새 요청은 시작하지 않는다.</summary>
        TooLong,
        /// <summary>이전 요청은 취소하고 새 요청을 시작한다.</summary>
        Start,
    }

    /// <summary>
    /// 새 번역 요청을 어떻게 처리할지와 그 뒤의 진행 상태를 정한다.
    /// 이전 요청은 SkipDuplicate가 아니면 항상 취소되므로, 그때 진행 상태도 함께 비운다 —
    /// 취소된 요청의 finally는 _cts가 이미 바뀌어 상태를 지우지 못하기 때문이다.
    /// 검증(빈 원문·길이 초과)을 통과해 실제로 시작하는 요청만 진행 중으로 등록한다.
    /// sourceTokens·tokenLimit은 길이 제한이 있는 내장 엔진에서만 의미가 있다 (그 외에는 0과 int.MaxValue).
    /// </summary>
    internal static (RequestPlan Plan, InFlightState Next) PlanRequest(InFlightState current, bool force, string signature,
        string text, int sourceTokens, int tokenLimit)
    {
        if (!force && current.Active && signature == current.Signature) return (RequestPlan.SkipDuplicate, current);
        if (text.Length == 0) return (RequestPlan.Empty, default);
        if (sourceTokens > tokenLimit) return (RequestPlan.TooLong, default);
        return (RequestPlan.Start, new InFlightState(true, signature));
    }
}
