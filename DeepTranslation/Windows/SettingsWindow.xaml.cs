using System.Globalization;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using DeepTranslation.Models;
using DeepTranslation.Services;
using Microsoft.Win32;

namespace DeepTranslation.Windows;

public partial class SettingsWindow : Window
{
    private static string AutoModel => UiText.Get("server.model.auto");
    private readonly LmStudioClient _client = new();
    private HotkeyGesture _gesture = HotkeyGesture.Default;

    private static readonly int[] IdleMinuteValues = { 0, 3, 5, 10 };
    private static readonly int[] ContextValues = { 4096, 8192, 16384, 32768 };
    private static readonly string[] ThemeValues = { "System", "Light", "Dark" };
    private static readonly string[] UiLanguageValues = { "en", "ko" };
    private static readonly string[] UiLanguageChoices = { "English", "한국어" };

    // 목록에 없는 컨텍스트 길이(settings.json에서 직접 바꾼 값)도 보존하려면 이 값 이상이어야 한다 (그보다 작으면 번역할 공간이 없다)
    private const int MinCustomContext = 1024;

    private CancellationTokenSource? _downloadCts;
    private CancellationTokenSource? _engineDownloadCts; // 모델 다운로드와 독립 (동시 진행 가능)
    // 닫기 확인(다운로드 중단 → 방금 받은 모델로 전환)을 이미 거쳤는지 — 저장·앱 종료가 먼저 물었으면 OnClosing에서 다시 묻지 않는다
    private bool _downloadCancelConfirmed;
    private bool _checkingEngine;
    private string? _pendingEngineTag; // 업데이트 확인으로 찾은 새 llama.cpp 태그 (설치 대기)
    private bool _suppressModelChanged;
    private bool _serverStatusIsHint = true; // 서버 상태줄이 기본 안내 문구인지 (언어 전환 시 다시 그림)
    private string _customPath;
    private string? _downloadedId; // 이 창에서 다운로드를 마친 카탈로그 모델 — 닫거나 저장할 때 선택과 다르면 전환을 묻는다
    private List<FileInfo> _retiredFiles = new(); // 정리할 옛 모델 파일 (ModelCatalog.Retired의 정확한 이름만)
    private readonly List<int> _contextValues = new(ContextValues); // 목록 + 설정 파일의 비표준 값

    /// <summary>모델 카드 한 줄 (ModelCards 템플릿이 바인딩). Summary: 설명·출처, Detail: 크기·실행 메모리·라이선스.
    /// Note: 툴팁에만 붙는 보충 설명 (예: 실행 메모리는 추정값).</summary>
    public sealed record ModelRow(string Name, string Badge, string Summary, string Detail, string State, bool Ready, string Note = "")
    {
        public Visibility BadgeVisibility => Badge.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility SummaryVisibility => Summary.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        public Visibility DetailVisibility => Detail.Length > 0 ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>줄이 잘려도 전부 읽을 수 있도록 모든 줄을 툴팁에 넣는다.</summary>
        public string Tip => string.Join("\n", new[] { Name, Summary, Detail, Note }.Where(t => t.Length > 0));
    }

    public SettingsWindow(int initialTab = 0)
    {
        InitializeComponent();
        SourceInitialized += (_, _) => ThemeManager.ApplyTitleBar(this);

        var s = App.Settings;
        UiText.Lang = s.UiLanguage;
        VersionText.Text = $"Deep Translation v{UpdateChecker.CurrentVersion}";
        ServerBox.Text = s.ServerUrl;
        ApiKeyBox.Text = s.ApiKey;
        _customPath = s.CustomModelPath;
        CustomPathBox.Text = _customPath;

        // 카탈로그 모델 뒤에 "내 GGUF 파일" 항목이 붙는다
        RefreshModelLabels();
        int modelIdx = s.EmbeddedModelId == ModelCatalog.CustomId ? ModelCatalog.All.Count : 0;
        for (int i = 0; i < ModelCatalog.All.Count; i++)
            if (ModelCatalog.All[i].Id == s.EmbeddedModelId) { modelIdx = i; break; }
        _suppressModelChanged = true;
        ModelList.SelectedIndex = modelIdx;
        _suppressModelChanged = false;
        // 받은 모델이 하나도 없으면 고를 수 있게 목록을 펼쳐 둔다 (고르면 접힌다)
        ModelToggle.IsChecked = !ModelCatalog.All.Any(m => m.IsDownloaded)
                                && ModelCatalog.Custom(_customPath) is not { IsDownloaded: true };

        foreach (var _ in IdleMinuteValues) IdleUnloadBox.Items.Add("");
        int idleIdx = Array.IndexOf(IdleMinuteValues, s.IdleUnloadMinutes);
        IdleUnloadBox.SelectedIndex = idleIdx >= 0 ? idleIdx : 2; // 목록에 없는 값이면 기본 5분

        // 목록에 없는 컨텍스트 길이는 저장할 때 8K로 되돌리지 않도록 목록 끝에 붙여 보존한다
        if (!_contextValues.Contains(s.ContextSize) && s.ContextSize >= MinCustomContext) _contextValues.Add(s.ContextSize);
        foreach (var _ in _contextValues) ContextBox.Items.Add("");
        int ctxIdx = _contextValues.IndexOf(s.ContextSize);
        ContextBox.SelectedIndex = ctxIdx >= 0 ? ctxIdx : 1; // 너무 작은 값이면 기본 8K

        bool embedded = s.EngineMode != "LmStudio";
        EmbeddedRadio.IsChecked = embedded;
        LmStudioRadio.IsChecked = !embedded;

        foreach (var _ in LanguageMaps.TargetChoices) TargetBox.Items.Add("");
        TargetBox.SelectedIndex = Math.Max(0, Array.IndexOf(LanguageMaps.TargetChoices, s.TargetLanguage));
        foreach (var _ in LanguageMaps.KoreanSourceChoices) KoreanSourceBox.Items.Add("");
        KoreanSourceBox.SelectedIndex = Math.Max(0, Array.IndexOf(LanguageMaps.KoreanSourceChoices, s.KoreanSourceTarget));

        GlossaryBox.Text = s.Glossary;

        foreach (var _ in ThemeValues) ThemeBox.Items.Add("");
        int themeIdx = Array.IndexOf(ThemeValues, s.Theme);
        ThemeBox.SelectedIndex = themeIdx >= 0 ? themeIdx : 0; // 알 수 없는 값이면 시스템 기본

        foreach (var c in UiLanguageChoices) UiLanguageBox.Items.Add(c);
        UiLanguageBox.SelectedIndex = Math.Max(0, Array.IndexOf(UiLanguageValues, s.UiLanguage));

        FillModelBox(Array.Empty<string>(), s.Model);

        _gesture = HotkeyGesture.TryParse(s.HotkeyGesture) ?? HotkeyGesture.Default;
        HotkeyBox.Text = _gesture.ToString();
        DoublePressCheck.IsChecked = s.HotkeyDoublePress || _gesture.IsCopyGesture;
        ApplyLanguage();

        HotkeyCheck.IsChecked = s.HotkeyEnabled;
        StartupCheck.IsChecked = s.RunAtStartup;
        UpdateCheck.IsChecked = s.AutoUpdateCheck;
        CursorCheck.IsChecked = s.PopupNearCursor;
        FocusCheck.IsChecked = s.CloseOnFocusLoss;
        SelectTab(initialTab);

        // 외부 서버 모드일 때만 서버에 모델 목록을 묻는다 (내장 모드에서 LM Studio를 깨우지 않게)
        Loaded += async (_, _) => { if (LmStudioRadio.IsChecked == true) await RefreshModelsAsync(silent: true); };
    }

    /// <summary>지정한 인덱스의 설정 탭으로 이동한다 (0: 엔진, 1: 번역, 2: 단축키, 3: 일반).</summary>
    public void SelectTab(int tabIndex)
    {
        NavList.SelectedIndex = tabIndex is >= 0 and < 4 ? tabIndex : 0;
    }

    private void Nav_Changed(object sender, SelectionChangedEventArgs e)
    {
        var pages = new UIElement[] { EnginePage, TranslationPage, HotkeyPage, GeneralPage };
        for (int i = 0; i < pages.Length; i++)
            pages[i].Visibility = i == NavList.SelectedIndex ? Visibility.Visible : Visibility.Collapsed;
    }

    private void UiLanguage_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (UiLanguageBox.SelectedIndex < 0 || !IsLoaded) return;
        UiText.Lang = UiLanguageValues[UiLanguageBox.SelectedIndex];
        ApplyLanguage();
    }

    /// <summary>고정 라벨(Tag)과 코드에서 채우는 목록·상태 문자열을 현재 언어로 다시 그린다. 선택 상태는 유지.</summary>
    private void ApplyLanguage()
    {
        Title = UiText.Get("title");
        UiText.Apply(this);

        RefreshModelLabels();
        RelabelItems(IdleUnloadBox, IdleMinuteValues.Select(m => m == 0 ? UiText.Get("idle.never") : UiText.Format("idle.min", m)));
        RelabelItems(ContextBox, _contextValues.Select(v =>
            (v % 1024 == 0 ? $"{v / 1024}K" : $"{v:N0}") + (v == 8192 ? $" · {UiText.Get("ctx.default")}" : "")));
        RelabelItems(ThemeBox, ThemeValues.Select(v => UiText.Get("theme." + v.ToLowerInvariant())));
        RelabelItems(TargetBox, LanguageMaps.TargetChoices.Select(LanguageName));
        RelabelItems(KoreanSourceBox, LanguageMaps.KoreanSourceChoices.Select(LanguageName));

        // 외부 서버 모델 목록의 "(자동)" 항목은 항상 첫 번째
        int modelSel = ModelBox.SelectedIndex;
        ModelBox.Items[0] = AutoModel;
        ModelBox.SelectedIndex = modelSel;

        RefreshEmbeddedUi();
        RefreshEngineUi();
        UpdateHotkeyUi(error: null);
        if (_serverStatusIsHint) ServerStatus.Text = UiText.Get("server.hint");

        // 스크린 리더용 접근성 이름을 현재 언어에 맞게 설정한다
        AutomationProperties.SetName(NavList, UiText.Get("nav.list.name"));
        AutomationProperties.SetName(ModelToggle, UiText.Get("engine.model.select.name"));
        AutomationProperties.SetName(ModelList, UiText.Get("engine.model.list.name"));
        AutomationProperties.SetName(CustomPathBox, UiText.Get("custom.path.name"));
        AutomationProperties.SetName(DownloadBar, UiText.Get("download.progress.model.name"));
        AutomationProperties.SetName(EngineDownloadBar, UiText.Get("download.progress.engine.name"));
        AutomationProperties.SetName(ContextBox, UiText.Get("engine.context"));
        AutomationProperties.SetName(IdleUnloadBox, UiText.Get("engine.idle"));
        AutomationProperties.SetName(ServerBox, UiText.Get("server.address.name"));
        AutomationProperties.SetName(ApiKeyBox, UiText.Get("server.apikey"));
        AutomationProperties.SetName(ModelBox, UiText.Get("server.model"));
        AutomationProperties.SetName(TargetBox, UiText.Get("target"));
        AutomationProperties.SetName(KoreanSourceBox, UiText.Get("target.korean"));
        AutomationProperties.SetName(GlossaryBox, UiText.Get("glossary"));
        AutomationProperties.SetName(HotkeyBox, UiText.Get("hotkey"));
        AutomationProperties.SetName(UiLanguageBox, UiText.Get("ui.language"));
        AutomationProperties.SetName(ThemeBox, UiText.Get("popup.theme"));
    }

    private static void RelabelItems(ComboBox box, IEnumerable<string> labels)
    {
        int sel = box.SelectedIndex;
        int i = 0;
        foreach (var l in labels) box.Items[i++] = l;
        box.SelectedIndex = sel;
    }

    /// <summary>언어 목록 표시명 — 영어 UI에서는 영어 이름, 저장값은 항상 한국어 키.</summary>
    private static string LanguageName(string koreanName) =>
        UiText.Lang == "ko" ? koreanName : LanguageMaps.ToEnglish(koreanName);

    /// <summary>상태 문구 색을 팔레트 키로 지정한다 (테마가 바뀌어도 따라가도록 리소스 참조).</summary>
    private static void SetTone(TextBlock text, string brushKey) =>
        text.SetResourceReference(TextBlock.ForegroundProperty, brushKey);

    // ---- 외부 서버 ----

    private string SelectedServerModel => ModelBox.SelectedIndex > 0 ? (string)ModelBox.SelectedItem : "";

    // 서버 모델을 바꾸면 그 이름에 맞는 자동 설정 안내를 갱신한다
    private void ServerModel_Changed(object sender, SelectionChangedEventArgs e) => RefreshProfileText();

    private void FillModelBox(IEnumerable<string> models, string current)
    {
        ModelBox.Items.Clear();
        ModelBox.Items.Add(AutoModel);
        foreach (var m in models) ModelBox.Items.Add(m);
        // 서버가 꺼져 있거나 목록에 없어도 저장된 모델은 유지한다
        if (current.Length > 0 && !ModelBox.Items.Contains(current)) ModelBox.Items.Add(current);
        ModelBox.SelectedItem = current.Length > 0 ? current : AutoModel;
    }

    private async Task RefreshModelsAsync(bool silent)
    {
        try
        {
            string current = SelectedServerModel;
            // 연결 테스트·새로고침은 항상 서버에 최신 상태를 다시 물어본다
            var models = await _client.GetModelsAsync(ServerBox.Text, CancellationToken.None, bypassCache: true,
                apiKey: ApiKeyBox.Text);
            FillModelBox(models, current);
            ServerStatus.Text = UiText.Format("server.ok", models.Count);
            SetTone(ServerStatus, "SuccessBrush");
            _serverStatusIsHint = false;
        }
        catch (Exception)
        {
            if (silent) return;
            ServerStatus.Text = UiText.Get("server.fail");
            SetTone(ServerStatus, "ErrorBrush");
            _serverStatusIsHint = false;
        }
    }

    private async void Preset_Click(object sender, RoutedEventArgs e)
    {
        ServerBox.Text = (string)((Button)sender).CommandParameter;
        await RefreshModelsAsync(silent: false);
    }

    /// <summary>프리셋 포트들을 동시에 확인해 응답한 첫 서버(프리셋 순서 우선)를 채운다.</summary>
    private async void Detect_Click(object sender, RoutedEventArgs e)
    {
        ServerStatus.Text = UiText.Get("server.detecting");
        SetTone(ServerStatus, "SubTextBrush");
        _serverStatusIsHint = false;

        var urls = PresetPanel.Children.OfType<Button>().Select(b => (string)b.CommandParameter).ToArray();
        var alive = await Task.WhenAll(urls.Select(async url =>
        {
            try { await _client.GetModelsAsync(url, CancellationToken.None, bypassCache: true); return true; }
            catch { return false; } // 꺼진 포트·다른 웹 서버(비 JSON 응답) 모두 미발견
        }));

        int found = Array.IndexOf(alive, true);
        if (found < 0)
        {
            ServerStatus.Text = UiText.Get("server.detect.none");
            SetTone(ServerStatus, "ErrorBrush");
            return;
        }
        ServerBox.Text = urls[found];
        await RefreshModelsAsync(silent: false);
    }

    private async void Test_Click(object sender, RoutedEventArgs e) => await RefreshModelsAsync(silent: false);

    private async void Refresh_Click(object sender, RoutedEventArgs e) => await RefreshModelsAsync(silent: false);

    // ---- 내장 엔진: 모델 ----

    private bool IsCustomSelected => ModelList.SelectedIndex == ModelCatalog.All.Count;

    /// <summary>선택한 모델. "내 GGUF 파일"인데 파일을 아직 고르지 않았으면 null.</summary>
    private ModelCatalog.ModelInfo? SelectedModel => IsCustomSelected
        ? ModelCatalog.Custom(_customPath)
        : ModelCatalog.All[Math.Max(0, ModelList.SelectedIndex)];

    private void EngineMode_Changed(object sender, RoutedEventArgs e)
    {
        bool embedded = EmbeddedRadio.IsChecked == true;
        EmbeddedPanel.Visibility = embedded ? Visibility.Visible : Visibility.Collapsed;
        LmStudioPanel.Visibility = embedded ? Visibility.Collapsed : Visibility.Visible;
        if (!embedded && IsLoaded) _ = RefreshModelsAsync(silent: true);
    }

    private void EmbeddedModel_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_suppressModelChanged) return;
        RefreshEmbeddedUi();
    }

    // 마우스로 고르면 목록을 접는다 (키보드 화살표 이동 중에는 펼친 채로 둔다)
    private void ModelList_MouseUp(object sender, MouseButtonEventArgs e) => ModelToggle.IsChecked = false;

    // 다운로드·삭제·파일 선택 후 카드의 다운로드 완료/안 됨 표시를 갱신한다
    private void RefreshModelLabels()
    {
        _suppressModelChanged = true;
        int sel = ModelList.SelectedIndex;
        var rows = ModelCatalog.All.Select(m => new ModelRow(
            m.DisplayName,
            ModelBadge(m),
            JoinParts(UiText.Get("model.desc." + m.Id), SourceText(m)),
            JoinParts(UiText.Format("model.size", m.SizeText), UiText.Format("model.run", Num(m.RunGb)), UiText.Get(m.LicenseKey)),
            ModelState(m),
            m.IsDownloaded,
            UiText.Get("model.run.estimate"))).ToList();
        var custom = ModelCatalog.Custom(_customPath);
        rows.Add(new ModelRow(UiText.Get("custom.name"), "", custom?.DisplayName ?? UiText.Get("custom.detail"),
            UiText.Get("license.custom"),
            custom is { IsDownloaded: true } ? custom.SizeText : "", custom is { IsDownloaded: true }));
        ModelList.ItemsSource = rows;
        ModelList.SelectedIndex = Math.Max(0, sel);
        _suppressModelChanged = false;
    }

    private static string JoinParts(params string[] parts) => string.Join(" · ", parts.Where(p => p.Length > 0));

    /// <summary>숫자 표시 (문화권과 무관하게 소수점은 '.': 0.2, 6.5, 4).</summary>
    private static string Num(double v) => v.ToString("0.##", CultureInfo.InvariantCulture);

    // 배지: 기본 모델이면 '권장', 그리고 용도 태그 하나
    private static string ModelBadge(ModelCatalog.ModelInfo m) => JoinParts(
        m.Id == ModelCatalog.DefaultId ? UiText.Get("model.tag.recommended") : "",
        m.Tag.Length > 0 ? UiText.Get("model.tag." + m.Tag) : "");

    // 출처: 제작사가 직접 올린 파일인지, 다른 사람이 GGUF로 변환한 파일인지
    private static string SourceText(ModelCatalog.ModelInfo m) => m.Source.Length == 0 ? ""
        : UiText.Format(m.SourceIsMaker ? "model.source.maker" : "model.source.convert", m.Source);

    // 상태: 다운로드 완료 / 일부 받음(.part 크기) / 다운로드 안 됨
    private static string ModelState(ModelCatalog.ModelInfo m) =>
        m.IsDownloaded ? UiText.Get("model.downloaded")
        : m.PartialBytes > 0 ? UiText.Format("model.partial", ModelCatalog.GbText(m.PartialBytes))
        : UiText.Get("model.not_downloaded");

    /// <summary>선택 모델 기준으로 동작 버튼·상태 표시·안내 줄을 갱신한다.</summary>
    private void RefreshEmbeddedUi()
    {
        bool custom = IsCustomSelected;
        CatalogActions.Visibility = custom ? Visibility.Collapsed : Visibility.Visible;
        CustomActions.Visibility = custom ? Visibility.Visible : Visibility.Collapsed;
        var m = SelectedModel;
        RefreshProfileText();
        RefreshReplacedNotice(custom ? null : m);
        RefreshRetiredFiles();
        if (custom)
        {
            DownloadStatus.Text = UiText.Get(m == null ? "custom.none" : m.IsDownloaded ? "custom.ready" : "custom.missing");
            return;
        }

        bool downloading = _downloadCts != null;
        bool downloaded = m!.IsDownloaded;
        long partial = downloaded ? 0 : m.PartialBytes;
        DownloadButton.Content = UiText.Get(downloading ? "download.cancel" : partial > 0 ? "engine.download.resume" : "engine.download");
        DownloadButton.Visibility = downloading || !downloaded ? Visibility.Visible : Visibility.Collapsed;
        // 받다 만 파일(.part)만 있어도 지울 수 있게 삭제 버튼을 보인다
        DeleteModelButton.Visibility = !downloading && (downloaded || partial > 0) ? Visibility.Visible : Visibility.Collapsed;
        if (!downloading)
            DownloadStatus.Text = downloaded ? UiText.Get("model.ready")
                : partial > 0 ? UiText.Format("model.partial.status", ModelCatalog.GbText(partial), m.SizeText)
                : UiText.Format("model.required", m.SizeText);
    }

    /// <summary>선택한 모델(내장)과 서버 모델(외부)의 자동 설정 안내 줄을 갱신한다.</summary>
    private void RefreshProfileText()
    {
        // 내장: 선택한 모델의 GGUF 파일 이름 전체 (사용자 GGUF를 아직 고르지 않았으면 비움). 생각 끄기는 llama.cpp 기동 인자라 Ollama 경로에는 없다
        var m = SelectedModel;
        ProfileText.Text = m == null ? "" : ProfileLine(m.ProfileName, thinkingApplies: !OllamaEngine.UseOllamaBackend);
        ProfileText.Visibility = ProfileText.Text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; // 빈 줄 높이를 남기지 않는다
        // 외부: 서버 모델명. 자동이면 번역할 때 서버가 고른 모델로 정해진다
        string server = SelectedServerModel;
        ServerProfileText.Text = ProfileLine(server.Length > 0 ? server : null, thinkingApplies: false);
    }

    /// <summary>자동 설정(ModelProfile) 안내 한 줄. name이 null이면 외부 서버 자동 선택.</summary>
    private static string ProfileLine(string? name, bool thinkingApplies)
    {
        var s = App.Settings;
        var p = name == null ? null : ModelProfile.For(name);
        // Qwen3.5 생각 끄기는 샘플링이 아니라 엔진 기동 인자라서 UseModelProfile과 무관하게 적용된다
        bool thinkOff = thinkingApplies && p is { ThinkingOff: true };
        if (!s.UseModelProfile)
            return UiText.Format("profile.off", Num(s.Temperature)) + (thinkOff ? " · " + UiText.Get("profile.thinkoff") : "");
        if (name == null) return UiText.Get("profile.server_auto");
        if (p == null) return UiText.Format("profile.none", Num(s.Temperature));

        var parts = new List<string> { UiText.Format("profile.temp", Num(p.Temperature)) };
        if (p.TopP is { } topP) parts.Add($"top_p {Num(topP)}");
        if (p.UserTurnPrompt) parts.Add(UiText.Get("profile.userturn"));
        if (thinkOff) parts.Add(UiText.Get("profile.thinkoff"));
        return UiText.Format("profile.on", p.Family, string.Join(" · ", parts));
    }

    /// <summary>
    /// 교체·제거 안내: 설정이 옛 모델에서 후속 모델로 옮겨졌고(AppSettings.ReplacedModelId), 지금 고른 모델이 그 후속 모델이며,
    /// 파일이 아직 없을 때만 보인다. 교체(Hy-MT2 → Hy-MT3)와 목록에서 뺀 모델(RetiredModel.Removed)은 문구가 다르다.
    /// </summary>
    private void RefreshReplacedNotice(ModelCatalog.ModelInfo? selected)
    {
        string from = App.Settings.ReplacedModelId;
        bool show = from.Length > 0 && selected is { IsDownloaded: false } && selected.Id == AppSettings.ReplacementModelId(from);
        ReplacedNotice.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;

        var retired = ModelCatalog.Retired.FirstOrDefault(r => r.Id == from);
        string oldName = retired?.DisplayName ?? from;
        bool removed = retired is { Removed: true };
        string text = UiText.Format(removed ? "model.removed" : "model.replaced", oldName, selected!.DisplayName);
        // 뺀 모델의 파일이 남아 있으면 '내 GGUF 파일'로 계속 쓸 수 있다 (llama-server에 경로만 넘기므로 카탈로그와 무관)
        if (removed && File.Exists(Path.Combine(ModelCatalog.ModelsDir, retired!.FileName)))
            text += "\n" + UiText.Format("model.removed.reuse", oldName);
        ReplacedNotice.Text = text;
    }

    /// <summary>교체 안내를 다 본 상태(후속 모델을 받았거나 다른 모델을 골랐음)면 저장된 표시를 지운다. 지웠으면 true.</summary>
    private static bool ClearReplacedNoticeIfDone()
    {
        var s = App.Settings;
        if (s.ReplacedModelId.Length == 0) return false;
        if (s.EmbeddedModelId == AppSettings.ReplacementModelId(s.ReplacedModelId)
            && ModelCatalog.Find(s.EmbeddedModelId) is not { IsDownloaded: true })
            return false;
        s.ReplacedModelId = "";
        return true;
    }

    /// <summary>모델 폴더의 옛 모델 파일(ModelCatalog.Retired의 정확한 이름)을 찾아 정리 줄을 갱신한다.</summary>
    private void RefreshRetiredFiles()
    {
        // 사용자 GGUF(저장된 값과 이 창에서 고른 값)가 가리키는 파일은 정리 대상에서 뺀다
        _retiredFiles = ModelCatalog.FindRetiredFiles(ModelCatalog.ModelsDir, new[] { App.Settings.CustomModelPath, _customPath });
        RetiredPanel.Visibility = _retiredFiles.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        if (_retiredFiles.Count > 0)
            RetiredText.Text = UiText.Format("retired.found", _retiredFiles.Count, ModelCatalog.GbText(_retiredFiles.Sum(f => f.Length)));
    }

    private void DeleteRetired_Click(object sender, RoutedEventArgs e)
    {
        RefreshRetiredFiles(); // 확인 대화상자에는 지금 있는 파일만 보인다
        if (_retiredFiles.Count == 0) return;
        string list = string.Join("\n", _retiredFiles.Select(f => $"{f.Name} ({ModelCatalog.GbText(f.Length)})"));
        if (MessageBox.Show(this, UiText.Format("retired.confirm", list),
                "Deep Translation", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        // 한 파일이 실패해도 나머지는 지운다. 실패는 모아서 한 번만 알린다
        // (DownloadStatus는 진행 중인 다운로드가 덮어쓰므로 대화상자로 알린다)
        var failed = new List<string>();
        string firstError = "";
        foreach (var f in _retiredFiles)
        {
            try { f.Delete(); }
            catch (Exception ex)
            {
                if (failed.Count == 0) firstError = ex.Message;
                failed.Add(f.Name);
            }
        }
        RefreshRetiredFiles();
        if (failed.Count > 0)
            MessageBox.Show(this, UiText.Format("retired.delete.failed", string.Join("\n", failed), firstError),
                "Deep Translation", MessageBoxButton.OK, MessageBoxImage.Warning);
    }

    private void BrowseCustom_Click(object sender, RoutedEventArgs e)
    {
        var dlg = new OpenFileDialog { Filter = "GGUF (*.gguf)|*.gguf", Title = UiText.Get("custom.name") };
        // 목록에서 뺀 모델의 파일이 남아 있으면 앱 모델 폴더(숨김 폴더인 AppData 아래)를 먼저 연다 — 교체 안내의 '계속 쓰기' 경로
        bool removedFileLeft = ModelCatalog.Retired.Any(r => r.Removed && File.Exists(Path.Combine(ModelCatalog.ModelsDir, r.FileName)));
        string? dir = File.Exists(_customPath) ? Path.GetDirectoryName(_customPath)
            : removedFileLeft ? ModelCatalog.ModelsDir
            : LmStudioModelsDir();
        if (dir != null) dlg.InitialDirectory = dir;
        if (dlg.ShowDialog(this) != true) return;

        _customPath = dlg.FileName;
        CustomPathBox.Text = _customPath;
        RefreshModelLabels();
        RefreshEmbeddedUi();
    }

    // LM Studio가 모델을 받는 폴더 (신버전 ~/.lmstudio/models, 구버전 ~/.cache/lm-studio/models)
    private static string? LmStudioModelsDir()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new[] { Path.Combine(home, ".lmstudio", "models"), Path.Combine(home, ".cache", "lm-studio", "models") }
            .FirstOrDefault(Directory.Exists);
    }

    private async void Download_Click(object sender, RoutedEventArgs e)
    {
        if (_downloadCts != null) // 진행 중이면 버튼은 [취소]로 동작
        {
            _downloadCts.Cancel();
            return;
        }

        var m = SelectedModel;
        if (m == null || m.IsDownloaded) return;

        // 대상 드라이브의 여유 공간: (전체 크기 - 받아 둔 .part) + 여유분. 모자라면 시작하지 않는다 (알 수 없으면 검사를 건너뛴다)
        long needed = m.RequiredDiskBytes;
        if (ModelCatalog.ModelsDriveFreeSpace() is { } drive && drive.FreeBytes < needed)
        {
            DownloadStatus.Text = UiText.Format("download.disk_full", drive.Drive,
                ModelCatalog.GbText(needed), ModelCatalog.GbText(drive.FreeBytes));
            return;
        }

        // 실행 메모리가 PC RAM보다 크면 경고한다. 그래픽 카드 메모리로 실행될 수 있으므로 막지는 않고 사용자가 고르게 한다.
        // 받다 만 파일(.part)이 있으면 처음 받을 때 이미 경고를 보고 받기로 한 것이므로 이어받기에서는 다시 묻지 않는다
        long ram = ModelCatalog.TotalPhysicalMemoryBytes();
        if (ram > 0 && m.RunGb * 1073741824.0 > ram && m.PartialBytes == 0
            && MessageBox.Show(this, UiText.Format("download.ram_warning", m.DisplayName, Num(m.RunGb), ModelCatalog.GbText(ram)),
                "Deep Translation", MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
            return;

        var cts = _downloadCts = new CancellationTokenSource();
        ModelList.IsEnabled = false; // 받는 동안 모델 변경 방지
        DownloadBar.Visibility = Visibility.Visible;
        DownloadBar.Value = 0;
        RefreshEmbeddedUi();
        string? message = null; // 결과 안내 (완료 후 상태 갱신에 덮이지 않게 마지막에 표시)
        try
        {
            // 해시는 .part를 최종 이름으로 바꾸기 전에 검증한다 — 최종 이름에는 검증된 파일만 남는다
            await ModelDownloader.DownloadAsync(m.Url, m.FilePath, m.SizeBytes,
                (received, total) =>
                {
                    double pct = received * 100.0 / total;
                    DownloadBar.Value = pct;
                    DownloadStatus.Text = $"{received / 1048576.0:0} / {total / 1048576.0:0} MB ({pct:0}%)";
                }, cts.Token, m.Sha256,
                onVerifying: () => DownloadStatus.Text = UiText.Get("download.verifying"));
            _downloadedId = m.Id;
            if (ClearReplacedNoticeIfDone()) App.Settings.Save(); // 교체 안내 표시만 지운다 (창의 다른 미저장 변경은 그대로)
        }
        catch (OperationCanceledException)
        {
            message = UiText.Get("download.cancelled");
        }
        catch (Exception ex)
        {
            // 서버가 파일을 줄 수 없다고 답했으면(4xx) 다시 눌러도 같으므로 이어받기 대신 앱 업데이트를 안내한다.
            // 그 밖의 실패는 받다 만 파일이 남아 있을 때만 이어받기를 안내한다. 크기·해시 불일치는 .part를 지우므로 붙지 않는다
            message = UiText.Format("download.failed", ex.Message)
                      + (ModelDownloader.IsUnavailable(ex) ? UiText.Get("download.failed.unavailable")
                          : File.Exists(m.PartPath) ? UiText.Get("download.failed.resume") : "");
        }
        finally
        {
            _downloadCts = null;
            cts.Dispose();
            ModelList.IsEnabled = true;
            DownloadBar.Visibility = Visibility.Collapsed;
            RefreshModelLabels();
            RefreshEmbeddedUi();
            if (message != null) DownloadStatus.Text = message;
        }
    }

    private void DeleteModel_Click(object sender, RoutedEventArgs e)
    {
        // 사용자 GGUF는 앱 소유가 아니므로 삭제 버튼 자체가 숨겨져 있다
        if (SelectedModel is not { IsCustom: false } m) return;
        // 다 받은 파일이 없으면 받다 만 파일(.part)만 지운다는 것을 알린다
        string confirm = m.IsDownloaded
            ? UiText.Format("delete.confirm", m.DisplayName, m.SizeText)
            : UiText.Format("delete.confirm.partial", m.DisplayName, ModelCatalog.GbText(m.PartialBytes));
        if (MessageBox.Show(this, confirm,
                "Deep Translation", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
            return;

        try
        {
            // 실행 중인 엔진이 파일을 잡고 있으면 먼저 내린다
            if (EmbeddedEngine.RunningModelId == m.Id) EmbeddedEngine.Stop();
            if (File.Exists(m.FilePath)) File.Delete(m.FilePath);
            if (File.Exists(m.FilePath + ".part")) File.Delete(m.FilePath + ".part");
        }
        catch (Exception ex)
        {
            DownloadStatus.Text = UiText.Format("delete.failed", ex.Message);
            return;
        }
        RefreshModelLabels();
        RefreshEmbeddedUi();
    }

    // ---- 내장 엔진: 엔진 바이너리·업데이트 ----

    /// <summary>
    /// 활성 백엔드의 설치·업데이트 상태에 맞춰 엔진 카드를 갱신한다.
    /// 버튼 하나가 상태에 따라 [엔진 다운로드] → [업데이트 확인] → [bXXXX 설치] → (진행 중) [취소]로 바뀐다.
    /// </summary>
    private void RefreshEngineUi()
    {
        bool ollama = OllamaEngine.UseOllamaBackend;
        bool installed = ollama ? OllamaEngine.IsBinaryInstalled : EmbeddedEngine.IsBinaryInstalled;
        bool downloading = _engineDownloadCts != null;
        bool busy = downloading || _checkingEngine;

        BackendInfo.Text = ollama
            ? UiText.Format("engine.auto.ollama", OllamaEngine.OllamaVersion)
            : UiText.Format("engine.auto.llama", EmbeddedEngine.Tag);
        // Ollama 경로는 컨텍스트가 모델 최초 등록 때 고정되므로 여기서 바꿀 수 없다
        ContextRow.Visibility = ollama ? Visibility.Collapsed : Visibility.Visible;
        RetryGpuButton.Visibility = !ollama && !busy && EmbeddedEngine.IsCpuFallback ? Visibility.Visible : Visibility.Collapsed;
        ResetVersionButton.Visibility = !ollama && !busy && App.Settings.LlamaVersion.Length > 0
            ? Visibility.Visible : Visibility.Collapsed;

        EngineDownloadButton.IsEnabled = !_checkingEngine;
        EngineDownloadButton.Content =
            downloading ? UiText.Get("download.cancel") // 창 아래 [취소]와 구별
            : !installed ? UiText.Get("engine.binary.download")
            : _pendingEngineTag != null ? UiText.Format("engine.update.install", _pendingEngineTag)
            : UiText.Get("engine.update.check");
        // Ollama는 버전 고정 — 설치된 뒤에는 할 일이 없다
        EngineDownloadButton.Visibility = ollama && installed && !downloading ? Visibility.Collapsed : Visibility.Visible;
        if (busy) return; // 진행 중 텍스트는 진행 콜백이 갱신한다

        EngineStatus.Text =
            !installed ? UiText.Get(ollama ? "engine.missing.ollama" : "engine.missing.llama")
            : _pendingEngineTag != null ? UiText.Format("engine.update.available", _pendingEngineTag)
            : UiText.Get("engine.installed") + (!ollama && EmbeddedEngine.IsCpuFallback ? " · " + UiText.Get("engine.cpu") : "");
    }

    private async void EngineDownload_Click(object sender, RoutedEventArgs e)
    {
        if (_engineDownloadCts != null) // 진행 중이면 버튼은 [취소]로 동작
        {
            _engineDownloadCts.Cancel();
            return;
        }

        bool ollama = OllamaEngine.UseOllamaBackend;
        bool installed = ollama ? OllamaEngine.IsBinaryInstalled : EmbeddedEngine.IsBinaryInstalled;
        if (installed && _pendingEngineTag == null)
        {
            await CheckEngineUpdateAsync();
            return;
        }

        string? newTag = installed ? _pendingEngineTag : null; // null = 현재 버전 설치
        var cts = _engineDownloadCts = new CancellationTokenSource();
        EngineDownloadBar.Visibility = Visibility.Visible;
        EngineDownloadBar.Value = 0;
        RefreshEngineUi();
        string? message = null; // 결과 안내 (완료 후 상태 갱신에 덮이지 않게 마지막에 표시)
        try
        {
            void OnProgress(long received, long total)
            {
                double pct = total > 0 ? received * 100.0 / total : 0;
                EngineDownloadBar.Value = pct;
                EngineStatus.Text = $"{received / 1048576.0:0} / {total / 1048576.0:0} MB ({pct:0}%)";
            }
            if (ollama)
                await OllamaEngine.DownloadBinaryAsync(OnProgress, cts.Token);
            else if (newTag != null)
            {
                await EmbeddedEngine.InstallVersionAsync(newTag, OnProgress, cts.Token);
                _pendingEngineTag = null;
                message = UiText.Format("engine.update.done", newTag);
            }
            else
                await EmbeddedEngine.DownloadBinaryAsync(OnProgress, cts.Token);
        }
        catch (OperationCanceledException)
        {
            message = UiText.Get("download.cancelled");
        }
        catch (Exception ex)
        {
            message = UiText.Format("download.failed", ex.Message);
        }
        finally
        {
            _engineDownloadCts = null;
            cts.Dispose();
            EngineDownloadBar.Visibility = Visibility.Collapsed;
            RefreshEngineUi();
            if (message != null) EngineStatus.Text = message;
        }
    }

    private async Task CheckEngineUpdateAsync()
    {
        _checkingEngine = true;
        RefreshEngineUi();
        EngineStatus.Text = UiText.Get("engine.update.checking");
        string? message = null;
        try
        {
            _pendingEngineTag = await EmbeddedEngine.CheckUpdateAsync(CancellationToken.None);
            if (_pendingEngineTag == null) message = UiText.Format("engine.update.latest", EmbeddedEngine.Tag);
        }
        catch (Exception ex)
        {
            message = UiText.Format("engine.update.failed", ex.Message);
        }
        finally
        {
            _checkingEngine = false;
            RefreshEngineUi();
            if (message != null) EngineStatus.Text = message;
        }
    }

    private void RetryGpu_Click(object sender, RoutedEventArgs e)
    {
        EmbeddedEngine.RetryGpu();
        RefreshEngineUi();
        EngineStatus.Text = UiText.Get("engine.gpu.retried");
    }

    private void ResetVersion_Click(object sender, RoutedEventArgs e)
    {
        EmbeddedEngine.ResetToDefaultVersion();
        _pendingEngineTag = null;
        RefreshEngineUi();
    }

    private bool IsDownloading => _downloadCts != null || _engineDownloadCts != null;

    /// <summary>다운로드가 진행 중이면 중단 여부를 확인한다. 계속 진행할 것이면 false.</summary>
    private bool ConfirmCancelDownload()
    {
        if (!IsDownloading) return true;
        return MessageBox.Show(this, UiText.Get("download.close_confirm"),
            "Deep Translation", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
    }

    /// <summary>
    /// 이 창에서 받은 모델이 selectedId(저장될 선택)와 다르면 그 모델로 바꿀지 묻는다. 바꿀 모델 또는 null.
    /// 다운로드 중단 확인이 끝난 뒤에 따로 묻는다 — 두 대화상자가 함께 뜨지 않는다. 한 창에서 한 번만 묻는다.
    /// </summary>
    private ModelCatalog.ModelInfo? AskSwitchToDownloaded(string selectedId)
    {
        if (_downloadedId == null || _downloadedId == selectedId) return null;
        if (ModelCatalog.Find(_downloadedId) is not { IsDownloaded: true } m) return null;
        _downloadedId = null;
        string current = selectedId == ModelCatalog.CustomId ? UiText.Get("custom.name")
            : ModelCatalog.Find(selectedId)?.DisplayName ?? selectedId;
        return MessageBox.Show(this, UiText.Format("download.switch_confirm", m.DisplayName, current),
            "Deep Translation", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes ? m : null;
    }

    /// <summary>
    /// 저장하지 않고 닫을 때의 확인. 순서: 다운로드 중단 확인 → 방금 받은 모델로 전환할지.
    /// 닫지 않을 것이면 false. 전환하면 모델 선택만 저장한다 (창의 다른 미저장 변경은 저장하지 않는다).
    /// </summary>
    private bool ConfirmCloseWithoutSave()
    {
        if (!ConfirmCancelDownload()) return false;
        // 저장된 선택과 비교한다. 외부 서버를 쓰고 있으면 내장 모델 선택은 쓰이지 않으므로 묻지 않는다
        var s = App.Settings;
        if (s.EngineMode == "Embedded" && AskSwitchToDownloaded(s.EmbeddedModelId) is { } m)
        {
            s.EmbeddedModelId = m.Id;
            ClearReplacedNoticeIfDone();
            App.Instance.ApplySettings(); // 저장하고 실행 중 엔진에 반영한다
        }
        return true;
    }

    /// <summary>앱 종료 전 닫기 확인(다운로드 중단·모델 전환)을 하고, 확인된 경우 창 닫기 시 중복 확인을 막는다.</summary>
    public bool ConfirmCloseForExit()
    {
        if (!ConfirmCloseWithoutSave()) return false;
        _downloadCancelConfirmed = true;
        return true;
    }

    /// <summary>강제 종료(업데이트 설치 등) 시 닫기 확인(다운로드 중단·모델 전환)을 건너뛴다.</summary>
    public void SkipDownloadConfirm() => _downloadCancelConfirmed = true;

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        if (!_downloadCancelConfirmed)
        {
            if (!ConfirmCloseWithoutSave())
            {
                e.Cancel = true;
                return;
            }
            _downloadCancelConfirmed = true;
        }
        base.OnClosing(e);
    }

    protected override void OnClosed(EventArgs e)
    {
        _downloadCts?.Cancel(); // 창이 닫히면 진행 중 다운로드 중단 (.part가 남아 이어받기 가능)
        _engineDownloadCts?.Cancel();
        UiText.Lang = App.Settings.UiLanguage; // 저장하지 않고 닫은 경우 미리보기 언어를 원래 설정으로 복원
        base.OnClosed(e);
    }

    // ---- 단축키 설정 ----

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        var key = e.Key switch
        {
            Key.ImeProcessed => e.ImeProcessedKey,
            Key.System => e.SystemKey,
            _ => e.Key
        };

        // 수정키 없이(또는 Shift만) 누른 Tab·Esc는 포커스 이동·창 닫기가 동작하도록 통과시킨다
        var mods = Keyboard.Modifiers;
        if ((key == Key.Tab || key == Key.Escape) && (mods == ModifierKeys.None || mods == ModifierKeys.Shift))
            return;

        e.Handled = true; // 캡처 중 다른 컨트롤로 포커스가 이동하지 않게 모두 삼킨다

        var gesture = HotkeyGesture.FromKey(mods, key);
        if (gesture == null) return; // 수정키만 누른 상태 — 나머지 키 입력을 기다림

        if (!gesture.IsValid)
        {
            UpdateHotkeyUi(UiText.Get("hotkey.invalid"));
            return;
        }

        _gesture = gesture;
        HotkeyBox.Text = gesture.ToString();
        if (gesture.IsCopyGesture) DoublePressCheck.IsChecked = true;
        UpdateHotkeyUi(error: null);
    }

    private void DoublePress_Changed(object sender, RoutedEventArgs e) => UpdateHotkeyUi(error: null);

    private void HotkeyReset_Click(object sender, RoutedEventArgs e)
    {
        _gesture = HotkeyGesture.Default;
        HotkeyBox.Text = _gesture.ToString();
        DoublePressCheck.IsChecked = true;
        UpdateHotkeyUi(error: null);
    }

    private void UpdateHotkeyUi(string? error)
    {
        // Ctrl+C는 일반 복사와 겹치므로 두 번 누르기를 강제한다
        DoublePressCheck.IsEnabled = !_gesture.IsCopyGesture;

        if (error != null)
        {
            HotkeyHint.Text = error;
            SetTone(HotkeyHint, "ErrorBrush");
            return;
        }

        SetTone(HotkeyHint, "SubTextBrush");
        bool doublePress = DoublePressCheck.IsChecked == true;
        HotkeyHint.Text = _gesture.IsCopyGesture
            ? UiText.Get("hotkey.copy")
            : UiText.Format(doublePress ? "hotkey.double.desc" : "hotkey.single.desc", _gesture);
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        if (!ConfirmCancelDownload()) return;
        _downloadCancelConfirmed = true; // 저장이 닫기 확인을 대신한다 — Close() 뒤 OnClosing에서 다시 묻지 않는다

        // 저장할 선택(목록)이 방금 받은 모델과 다르면 바꿀지 묻는다 (내장 엔진으로 저장할 때만)
        if (EmbeddedRadio.IsChecked == true
            && AskSwitchToDownloaded(IsCustomSelected ? ModelCatalog.CustomId : SelectedModel!.Id) is { } downloaded)
        {
            for (int i = 0; i < ModelCatalog.All.Count; i++)
                if (ModelCatalog.All[i].Id == downloaded.Id) { ModelList.SelectedIndex = i; break; }
        }

        var s = App.Settings;
        s.EngineMode = LmStudioRadio.IsChecked == true ? "LmStudio" : "Embedded";
        s.EmbeddedModelId = IsCustomSelected ? ModelCatalog.CustomId : SelectedModel!.Id;
        s.CustomModelPath = _customPath;
        ClearReplacedNoticeIfDone(); // 후속 모델을 받았거나 다른 모델로 저장하면 교체 안내를 끝낸다
        s.ContextSize = _contextValues[Math.Max(0, ContextBox.SelectedIndex)];
        s.IdleUnloadMinutes = IdleMinuteValues[Math.Max(0, IdleUnloadBox.SelectedIndex)];
        s.ServerUrl = LmStudioClient.NormalizeBaseUrl(ServerBox.Text);
        s.ApiKey = ApiKeyBox.Text.Trim();
        s.Model = SelectedServerModel;
        s.TargetLanguage = LanguageMaps.TargetChoices[Math.Max(0, TargetBox.SelectedIndex)];
        s.KoreanSourceTarget = LanguageMaps.KoreanSourceChoices[Math.Max(0, KoreanSourceBox.SelectedIndex)];
        s.Glossary = GlossaryBox.Text;
        s.Theme = ThemeValues[Math.Max(0, ThemeBox.SelectedIndex)];
        s.HotkeyGesture = _gesture.ToString();
        s.HotkeyDoublePress = DoublePressCheck.IsChecked == true || _gesture.IsCopyGesture;
        s.HotkeyEnabled = HotkeyCheck.IsChecked == true;
        s.RunAtStartup = StartupCheck.IsChecked == true;
        s.AutoUpdateCheck = UpdateCheck.IsChecked == true;
        s.PopupNearCursor = CursorCheck.IsChecked == true;
        s.CloseOnFocusLoss = FocusCheck.IsChecked == true;
        s.UiLanguage = UiLanguageValues[Math.Max(0, UiLanguageBox.SelectedIndex)];

        App.Instance.ApplySettings();

        // 준비되지 않은 모델로 저장하는 것은 허용하되 안내한다
        if (s.EngineMode == "Embedded" && SelectedModel is not { IsDownloaded: true })
        {
            MessageBox.Show(this, IsCustomSelected
                    ? UiText.Get("save.nocustom")
                    : UiText.Format("save.nomodel", SelectedModel!.DisplayName),
                "Deep Translation", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        Close();
    }
}
