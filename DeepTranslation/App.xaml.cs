using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Threading;
using DeepTranslation.Models;
using DeepTranslation.Services;
using DeepTranslation.Windows;
using WinForms = System.Windows.Forms;

namespace DeepTranslation;

public partial class App : Application
{
    public static AppSettings Settings { get; private set; } = new();
    public static App Instance => (App)Current;

    private Mutex? _mutex;
    private WinForms.NotifyIcon? _tray;
    private WinForms.ToolStripMenuItem? _openMenuItem;
    private WinForms.ToolStripMenuItem? _updateMenuItem;
    private WinForms.ToolStripMenuItem? _settingsMenuItem;
    private WinForms.ToolStripMenuItem? _startupMenuItem;
    private WinForms.ToolStripMenuItem? _exitMenuItem;
    private KeyboardHookService? _hook;
    private TranslationWindow? _window;
    private SettingsWindow? _settingsWindow;
    private HotkeyGesture _gesture = HotkeyGesture.Default;

    // 업데이트 풍선 클릭 대기 중인 릴리스 정보 (null이면 업데이트 풍선이 아님 — 시작 안내 풍선과 구분)
    private UpdateChecker.UpdateInfo? _pendingUpdate;
    private bool _updateInstalling;

    /// <summary>현재 단축키의 표시용 문자열 (예: "Ctrl+C, C", "Alt+Q").</summary>
    public static string HotkeyDisplayText { get; private set; } = "Ctrl+C, C";

    /// <summary>안내 문구({0} 키를 누르세요)에 넣을 단축키 문자열.</summary>
    public static string HotkeyPromptKey { get; private set; } = "Ctrl+C, C";

    /// <summary>Ctrl+C가 아닌 단축키에 두 번 누르기가 켜져 있는지 여부.</summary>
    public static bool IsExtraDoublePress { get; private set; }

    // 클립보드 내용이 바뀔 때마다 증가하는 시퀀스 번호. 복사 완료를 폴링으로 즉시 감지하는 데 쓴다.
    [DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        UiText.Lang = AppSettings.DefaultUiLanguage();

        DispatcherUnhandledException += (s, ex) =>
        {
            MessageBox.Show(UiText.Format("err.unexpected", ex.Exception.Message),
                "Deep Translation", MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };

        // 화면 렌더(개발용 --render-ui <출력 폴더>): 설정 로드·뮤텍스·트레이·시작 프로그램 등록보다 앞에서 PNG만 그리고 끝낸다.
        // '-render…'로 시작하는 인자는 오타여도 이 분기로 와서 종료한다 (정상 시작으로 떨어지지 않는다).
        if (UiRenderer.IsRequested(e.Args))
        {
            int renderExit = 1;
            try { renderExit = UiRenderer.RenderAll(e.Args); }
            finally { Shutdown(renderExit); }
            return;
        }

        if (e.Args.Contains("--selftest"))
        {
            _ = RunSelfTestAsync(e.Args);
            return;
        }

        Settings = AppSettings.Load();
        UiText.Lang = Settings.UiLanguage;

        _mutex = new Mutex(true, @"Local\DeepTranslation_SingleInstance", out bool createdNew);
        if (!createdNew)
        {
            MessageBox.Show(UiText.Get("app.already_running"),
                "Deep Translation", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        ThemeManager.Apply(Settings); // 번역 창 생성 전에 팔레트를 확정한다
        SetupTray();

        _hook = new KeyboardHookService();
        _hook.HotkeyTriggered += OnHotkey;
        ConfigureHook();
        if (Settings.HotkeyEnabled) _hook.Start();

        // 첫 팝업이 즉시 뜨도록 번역 창을 미리 생성해 둔다 (표시는 하지 않음)
        _window = new TranslationWindow();

        // 설치 프로그램의 '자동 시작' 선택(레지스트리)을 설정에 먼저 반영한다.
        // 이 단계가 없으면 첫 실행 시 기본값(false)이 설치 시 등록된 Run 값을 지워버린다.
        if (!Settings.RunAtStartup && StartupManager.IsEnabled())
        {
            Settings.RunAtStartup = true;
            Settings.Save();
        }
        StartupManager.Sync(Settings.RunAtStartup);
        UpdateTrayStartupCheck();

        if (!e.Args.Contains("--autostart"))
        {
            bool needsModel = Settings.EngineMode != "LmStudio" && !HasAnyEmbeddedModel(Settings);
            if (needsModel)
            {
                _tray?.ShowBalloonTip(5000, UiText.Get("app.nomodel.title"),
                    UiText.Get("app.nomodel.body"), WinForms.ToolTipIcon.Info);
                // 시작 완료 직후 설정 창(엔진 탭)을 자동으로 열어 모델 다운로드를 안내한다
                _ = Dispatcher.BeginInvoke(() => ShowSettingsDialog(initialTab: 0), DispatcherPriority.ApplicationIdle);
            }
            else
            {
                _tray?.ShowBalloonTip(4000, UiText.Get("app.running.title"),
                    UiText.Format(IsExtraDoublePress ? "app.running.double" : "app.running.single", HotkeyPromptKey),
                    WinForms.ToolTipIcon.Info);
            }
        }

        // 하루 한 번(20시간 간격) 새 버전을 조용히 확인한다
        if (Settings.AutoUpdateCheck && DateTime.UtcNow - Settings.LastUpdateCheckUtc > TimeSpan.FromHours(20))
            _ = AutoUpdateCheckAsync();
    }

    /// <summary>내장 엔진 모드에서 바로 사용할 수 있는 로컬 모델이 하나라도 있는지 확인한다.</summary>
    private static bool HasAnyEmbeddedModel(AppSettings s) =>
        ModelCatalog.All.Any(m => m.IsDownloaded) ||
        (s.EmbeddedModelId == ModelCatalog.CustomId && ModelCatalog.Custom(s.CustomModelPath) is { IsDownloaded: true });

    /// <summary>시작 10초 뒤 새 버전을 확인하고, 있으면 트레이 풍선으로 알린다. 실패는 조용히 무시.</summary>
    private async Task AutoUpdateCheckAsync()
    {
        await Task.Delay(TimeSpan.FromSeconds(10)); // 시작 직후 부하·네트워크 초기화를 피한다
        Settings.LastUpdateCheckUtc = DateTime.UtcNow; // 확인 '시도' 시점 기록
        Settings.Save();

        var info = await UpdateChecker.CheckAsync(manual: false, CancellationToken.None);
        if (info == null || _tray == null) return;
        _pendingUpdate = info;
        _tray.ShowBalloonTip(8000, UiText.Get("update.title"),
            UiText.Format("update.balloon", info.Version),
            WinForms.ToolTipIcon.Info);
    }

    /// <summary>트레이 메뉴의 수동 업데이트 확인 — 새 버전이 있으면 설치 여부를 묻는다.</summary>
    private async Task ManualUpdateCheckAsync()
    {
        var info = await UpdateChecker.CheckAsync(manual: true, CancellationToken.None);
        if (info == null) return;
        var answer = MessageBox.Show(
            UiText.Format("update.confirm", info.Version),
            "Deep Translation", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes) await InstallUpdateAsync(info);
    }

    /// <summary>설치 프로그램을 임시 폴더에 내려받아 실행하고 앱을 종료한다 (종료·재시작은 설치 프로그램이 처리).</summary>
    private async Task InstallUpdateAsync(UpdateChecker.UpdateInfo info)
    {
        if (_updateInstalling) return; // 중복 클릭 방지
        _updateInstalling = true;
        try
        {
            _tray?.ShowBalloonTip(4000, UiText.Get("update.title"),
                UiText.Format("update.downloading", info.Version), WinForms.ToolTipIcon.Info);
            // 같은 릴리스의 SHA256SUMS.txt와 SHA-256이 일치할 때만 경로를 돌려준다. 아니면 IntegrityException (fail closed)
            string dest = await UpdateChecker.DownloadVerifiedInstallerAsync(info, null, CancellationToken.None);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(dest) { UseShellExecute = true });
            ExitApplication(force: true);
        }
        catch (Exception ex)
        {
            _updateInstalling = false;
            MessageBox.Show(UiText.Format("update.install_failed", ex.Message),
                "Deep Translation", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    /// <summary>설정의 단축키 문자열을 훅에 반영하고 표시용 텍스트를 갱신한다.</summary>
    private void ConfigureHook()
    {
        _gesture = HotkeyGesture.TryParse(Settings.HotkeyGesture) ?? HotkeyGesture.Default;
        bool doublePress = Settings.HotkeyDoublePress || _gesture.IsCopyGesture;

        if (_hook != null)
        {
            _hook.TriggerVkCode = _gesture.VkCode;
            _hook.NeedCtrl = _gesture.Ctrl;
            _hook.NeedAlt = _gesture.Alt;
            _hook.NeedShift = _gesture.Shift;
            _hook.NeedWin = _gesture.Win;
            _hook.RequireDoublePress = doublePress;
            _hook.DoublePressWindowMs = Settings.DoublePressWindowMs;
        }

        if (_gesture.IsCopyGesture)
        {
            HotkeyDisplayText = "Ctrl+C, C";
            HotkeyPromptKey = "Ctrl+C, C";
            IsExtraDoublePress = false;
        }
        else if (doublePress)
        {
            HotkeyDisplayText = UiText.Format("hotkey.tray.double", _gesture);
            HotkeyPromptKey = _gesture.ToString();
            IsExtraDoublePress = true;
        }
        else
        {
            HotkeyDisplayText = _gesture.ToString();
            HotkeyPromptKey = _gesture.ToString();
            IsExtraDoublePress = false;
        }

        if (_tray != null)
        {
            string text = $"Deep Translation — {HotkeyDisplayText}";
            _tray.Text = text.Length > 63 ? text[..63] : text;
        }
    }

    private void SetupTray()
    {
        _tray = new WinForms.NotifyIcon
        {
            Text = "Deep Translation — Ctrl+C, C",
            Visible = true,
            Icon = LoadAppIcon()
        };

        var menu = new WinForms.ContextMenuStrip();
        _openMenuItem = new WinForms.ToolStripMenuItem("", null, (s, e) => ShowTranslationWindow());
        _updateMenuItem = new WinForms.ToolStripMenuItem("", null, async (s, e) => await ManualUpdateCheckAsync());
        _settingsMenuItem = new WinForms.ToolStripMenuItem("", null, (s, e) => ShowSettingsDialog());
        _startupMenuItem = new WinForms.ToolStripMenuItem("")
        {
            Checked = Settings.RunAtStartup
        };
        _startupMenuItem.Click += (s, e) => ToggleStartup();
        _exitMenuItem = new WinForms.ToolStripMenuItem("", null, (s, e) => ExitApplication());

        menu.Items.Add(_openMenuItem);
        menu.Items.Add(_updateMenuItem);
        menu.Items.Add(_settingsMenuItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_startupMenuItem);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_exitMenuItem);

        RefreshTrayText();
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (s, e) => ShowTranslationWindow();
        // 업데이트 풍선 클릭 시 설치 시작 — 다른 풍선(시작 안내 등)은 _pendingUpdate가 없어 무시된다
        _tray.BalloonTipClicked += async (s, e) =>
        {
            if (_pendingUpdate is not { } update) return;
            _pendingUpdate = null;
            await InstallUpdateAsync(update);
        };
    }

    /// <summary>트레이 메뉴 항목 문구를 현재 UI 언어에 맞게 갱신한다.</summary>
    private void RefreshTrayText()
    {
        if (_openMenuItem != null) _openMenuItem.Text = UiText.Get("tray.open");
        if (_updateMenuItem != null) _updateMenuItem.Text = UiText.Get("tray.update");
        if (_settingsMenuItem != null) _settingsMenuItem.Text = UiText.Get("tray.settings");
        if (_startupMenuItem != null) _startupMenuItem.Text = UiText.Get("startup.run");
        if (_exitMenuItem != null) _exitMenuItem.Text = UiText.Get("tray.exit");
    }

    private static System.Drawing.Icon LoadAppIcon()
    {
        var sri = GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"))
                  ?? throw new InvalidOperationException(UiText.Get("err.icon_missing"));
        return new System.Drawing.Icon(sri.Stream);
    }

    /// <summary>단축키 감지 시 호출 — 클립보드 텍스트를 읽어 번역 창을 띄운다.</summary>
    private async void OnHotkey()
    {
        // 우리 번역 창 안에서 누른 단축키는 무시 (번역문 복사 시 재번역 방지)
        if (_window is { IsVisible: true, IsActive: true }) return;

        // 트리거 시점의 클립보드 시퀀스를 캡처해 두고, 복사로 값이 바뀌면 즉시 진행한다(고정 대기 제거).
        uint startSeq = GetClipboardSequenceNumber();

        int timeoutMs;
        if (_gesture.IsCopyGesture)
        {
            // Ctrl+C 두 번: 첫 번째 C가 이미 복사했을 수 있으므로 타임아웃 시에도 그냥 클립보드를 읽고 진행한다.
            timeoutMs = 300;
        }
        else
        {
            // Ctrl+C가 아닌 단축키는 복사가 일어나지 않았으므로 직접 복사 입력을 보낸다
            InputSimulator.SendCopy();
            timeoutMs = 500;
        }

        bool changed = await WaitForClipboardChangeAsync(startSeq, timeoutMs);

        // 합성 Ctrl+C가 아무것도 복사하지 못했으면(선택 없음, Office처럼 단축키를 가로채는 앱)
        // 이전 클립보드 내용을 엉뚱하게 번역하지 않고 안내만 띄운다
        if (!changed && !_gesture.IsCopyGesture)
        {
            _window ??= new TranslationWindow();
            _window.ShowNoSelection();
            return;
        }

        string text = await ReadClipboardTextAsync();
        ShowTranslationWindow(text, translate: true);
    }

    /// <summary>
    /// 클립보드 시퀀스 번호가 startSeq에서 바뀔 때까지 짧은 간격으로 폴링한다.
    /// 값이 바뀌면 즉시 true, 아니면 timeoutMs 후에 false를 반환한다.
    /// </summary>
    private static async Task<bool> WaitForClipboardChangeAsync(uint startSeq, int timeoutMs)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs)
        {
            if (GetClipboardSequenceNumber() != startSeq) return true;
            await Task.Delay(15);
        }
        return false;
    }

    private static async Task<string> ReadClipboardTextAsync()
    {
        for (int i = 0; i < 6; i++)
        {
            try
            {
                return Clipboard.ContainsText() ? Clipboard.GetText() : "";
            }
            catch (ExternalException)
            {
                // 다른 프로세스가 클립보드를 점유 중 — 잠시 후 재시도
                await Task.Delay(60);
            }
        }
        return "";
    }

    public void ShowTranslationWindow(string? text = null, bool translate = false)
    {
        _window ??= new TranslationWindow();
        if (translate) _window.ShowAndTranslate(text ?? "");
        else _window.ShowManual();
    }

    public void ShowSettingsDialog(Window? owner = null, int? initialTab = null)
    {
        if (_settingsWindow != null)
        {
            if (_settingsWindow.WindowState == WindowState.Minimized) _settingsWindow.WindowState = WindowState.Normal;
            if (initialTab is { } tab) _settingsWindow.SelectTab(tab);
            _settingsWindow.Activate();
            return;
        }

        var win = new SettingsWindow(initialTab ?? 0);
        _settingsWindow = win;
        // 지정된 소유자가 없거나 보이지 않아도 번역 창이 떠 있으면 소유자로 삼아 Topmost 번역 창에 가려지지 않게 한다
        var effectiveOwner = owner is { IsVisible: true } ? owner : _window is { IsVisible: true } ? _window : null;
        if (effectiveOwner != null) win.Owner = effectiveOwner;
        try { win.ShowDialog(); }
        finally { _settingsWindow = null; }
    }

    /// <summary>설정 저장 후 즉시 반영 (언어, 테마, 단축키, 훅, 자동 시작).</summary>
    public void ApplySettings()
    {
        Settings.Save();
        UiText.Lang = Settings.UiLanguage;
        ThemeManager.Apply(Settings);
        RefreshTrayText();
        ConfigureHook();
        _window?.ApplyLanguage();
        if (_hook != null)
        {
            if (Settings.HotkeyEnabled && !_hook.IsRunning) _hook.Start();
            else if (!Settings.HotkeyEnabled && _hook.IsRunning) _hook.Stop();
        }
        StartupManager.Sync(Settings.RunAtStartup);
        UpdateTrayStartupCheck();
        // 엔진 설정 반영 — 사용하지 않게 된 백엔드는 내리고, 활성 백엔드에 모델·유휴 변경을 반영한다
        if (Settings.EngineMode != "Embedded")
        {
            EmbeddedEngine.Stop();
            OllamaEngine.Stop();
        }
        else if (OllamaEngine.UseOllamaBackend)
        {
            EmbeddedEngine.Stop();
            OllamaEngine.ApplySettings(Settings);
        }
        else
        {
            OllamaEngine.Stop();
            EmbeddedEngine.ApplySettings(Settings);
        }
    }

    /// <summary>트레이 메뉴에서 자동 시작을 즉시 켜고 끈다.</summary>
    private void ToggleStartup()
    {
        Settings.RunAtStartup = !Settings.RunAtStartup;
        Settings.Save();
        StartupManager.Sync(Settings.RunAtStartup);
        UpdateTrayStartupCheck();
    }

    /// <summary>트레이 메뉴의 자동 시작 체크 표시를 현재 설정과 일치시킨다.</summary>
    private void UpdateTrayStartupCheck()
    {
        if (_startupMenuItem != null) _startupMenuItem.Checked = Settings.RunAtStartup;
    }

    private void ExitApplication(bool force = false)
    {
        if (_settingsWindow != null)
        {
            if (force) _settingsWindow.SkipDownloadConfirm();
            else if (!_settingsWindow.ConfirmCloseForExit()) return;
        }
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
            _tray = null;
        }
        _hook?.Dispose();
        _window?.ForceClose();
        EmbeddedEngine.Stop(); // 내장 엔진 프로세스 정리
        OllamaEngine.Stop();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_tray != null)
        {
            _tray.Visible = false;
            _tray.Dispose();
        }
        _hook?.Dispose();
        _mutex?.Dispose();
        ThemeManager.Shutdown(); // SystemEvents 구독 해제
        EmbeddedEngine.Stop(); // 모든 종료 경로에서 llama-server/ollama가 남지 않도록 보장
        OllamaEngine.Stop();
        base.OnExit(e);
    }

    /// <summary>
    /// GUI 없이 LM Studio 연결과 번역을 검증하는 개발용 모드.
    /// 사용: DeepTranslation.exe --selftest "번역할 문장" [--out 결과파일]
    /// </summary>
    private async Task RunSelfTestAsync(string[] args)
    {
        int exitCode = 0;
        var log = new StringBuilder();
        void Out(string s) { log.AppendLine(s); Console.WriteLine(s); }

        try
        {
            Settings = AppSettings.Load();
            var settings = Settings;
            ThemeManager.Apply(Settings);

            // UI 스모크 테스트: 창 XAML이 런타임에 정상 로드되는지 확인
            _ = new TranslationWindow();
            _ = new SettingsWindow();
            Out("ui: TranslationWindow / SettingsWindow OK");

            // 테마 검증: Light/Dark 적용 시 리소스 브러시가 실제로 바뀌는지 (Apply는 인스턴스를 교체한다)
            {
                ThemeManager.Apply(new AppSettings { Theme = "Light" });
                var lightBg = ((System.Windows.Media.SolidColorBrush)Resources["BgBrush"]).Color;
                ThemeManager.Apply(new AppSettings { Theme = "Dark" });
                var darkBg = ((System.Windows.Media.SolidColorBrush)Resources["BgBrush"]).Color;
                ThemeManager.Apply(Settings); // 사용자 설정 테마로 복원
                Out($"theme: light-bg={lightBg} dark-bg={darkBg} changed={lightBg != darkBg} (changed=True여야 정상)");
            }

            // SAC 상태 판정이 크래시 없이 동작하는지 확인 (SAC 꺼진 PC에서는 False)
            Out($"sac: on={EmbeddedEngine.IsSmartAppControlOn}");

            // 단축키 파싱 검증
            foreach (var g in new[] { "Ctrl+C", "Alt+Q", "Ctrl+Shift+T", "F9", "Q", "Shift+Q" })
            {
                var parsed = HotkeyGesture.TryParse(g);
                Out($"gesture: '{g}' -> {(parsed == null ? "null" : $"{parsed} vk=0x{parsed.VkCode:X2} valid={parsed.IsValid} copy={parsed.IsCopyGesture}")}");
            }

            // LlmGuard 검증: 캐시 저장/조회 (Language 필드 및 새 MakeKey 시그니처 포함)
            string key = LlmGuard.MakeKey("srv", "model-x", "Korean", "English", "", 0.2, "hello");
            LlmGuard.Store(key, "안녕", "model-x", "Korean");
            bool hit = LlmGuard.TryGet(key, out var cachedEntry);
            bool miss = !LlmGuard.TryGet(LlmGuard.MakeKey("srv", "model-x", "Korean", "English", "", 0.2, "different"), out _);
            // 용어집이 키에 반영되는지 — 다른 용어집이면 miss여야 한다
            bool glossaryMiss = !LlmGuard.TryGet(LlmGuard.MakeKey("srv", "model-x", "Korean", "English", "term=x", 0.2, "hello"), out _);
            Out($"guard-cache: hit={hit} text='{cachedEntry.Text}' model={cachedEntry.Model} lang={cachedEntry.Language} miss-on-other={miss} glossary-key={glossaryMiss}");

            // LlmGuard 검증: 전역 단일 실행 (동시 요청이 겹치지 않아야 함)
            int concurrent = 0, maxConcurrent = 0;
            var tasks = Enumerable.Range(0, 3).Select(_ => LlmGuard.RunExclusiveAsync(async () =>
            {
                int now = Interlocked.Increment(ref concurrent);
                maxConcurrent = Math.Max(maxConcurrent, now);
                await Task.Delay(80);
                Interlocked.Decrement(ref concurrent);
                return 0;
            }, CancellationToken.None)).ToArray();
            await Task.WhenAll(tasks);
            Out($"guard-serialize: maxConcurrent={maxConcurrent} (1이어야 정상)");

            // MarkerFilter 검증: 마커 있음/없음/개행 없는 짧은 출력/부분 도착
            {
                var f1 = new MarkerFilter();
                string body1 = f1.Finish("@@Korean@@\n안녕하세요");
                Out($"marker-present: lang={f1.MarkerLanguage} body='{body1}' (Korean/안녕하세요여야 정상)");

                var f2 = new MarkerFilter();
                string body2 = f2.Finish("Hello there");
                Out($"marker-absent: lang='{f2.MarkerLanguage}' body='{body2}' (빈 lang / 'Hello there'여야 정상)");

                var f3 = new MarkerFilter();
                string body3 = f3.Finish("@@English@@ Hello"); // 개행 없이 끝나는 짧은 출력
                Out($"marker-noline: lang={f3.MarkerLanguage} body='{body3}' (English/Hello여야 정상)");

                // 부분 도착 시뮬레이션: 마커가 덜 온 동안에는 표시 보류(빈 문자열), 완성 후 본문
                var f4 = new MarkerFilter();
                string p1 = f4.Process("@@Kor");             // 아직 마커 미완성 → 보류
                string p2 = f4.Process("@@Korean@@\n반가");    // 완성 → 본문
                Out($"marker-partial: hold='{p1}' after='{p2}' (hold는 빈 문자열, after는 '반가'여야 정상)");

                // 미등록 언어 마커는 ToDisplay가 null → 표시명 폴백 확인
                Out($"marker-todisplay: Korean->{LanguageMaps.ToDisplay("Korean")} Klingon->{LanguageMaps.ToDisplay("Klingon") ?? "null"}");
            }

            // BuildSystemPrompt 용어집 주입 검증
            {
                string promptNoGloss = LanguageMaps.BuildSystemPrompt("Korean", "English", "");
                string promptGloss = LanguageMaps.BuildSystemPrompt("Korean", "English", "LM Studio = LM Studio\n = 빈원어무시\nfoo=bar");
                bool hasMarker = promptGloss.Contains("@@Korean@@");
                bool noSectionWhenEmpty = !promptNoGloss.Contains("TERMINOLOGY");
                bool hasSectionWhenSet = promptGloss.Contains("TERMINOLOGY") && promptGloss.Contains("\"LM Studio\" → \"LM Studio\"") && promptGloss.Contains("\"foo\" → \"bar\"");
                bool ignoresBadLine = !promptGloss.Contains("빈원어무시");
                Out($"prompt: marker={hasMarker} noSectionEmpty={noSectionWhenEmpty} hasSectionSet={hasSectionWhenSet} ignoresBadLine={ignoresBadLine}");
            }

            // UpdateChecker 검증: 릴리스 JSON 파싱과 버전 비교 (네트워크 불필요)
            {
                string releaseJson = """
                    {"tag_name":"v9.9.9","assets":[
                      {"name":"other.zip","browser_download_url":"https://example.com/other.zip","size":1},
                      {"name":"DeepTranslation-Setup-9.9.9.exe","browser_download_url":"https://example.com/DeepTranslation-Setup-9.9.9.exe","size":12345}]}
                    """;
                var parsed = UpdateChecker.ParseLatest(releaseJson);
                bool parseOk = parsed != null && parsed.Version == new Version(9, 9, 9)
                    && parsed.InstallerUrl.EndsWith("DeepTranslation-Setup-9.9.9.exe") && parsed.InstallerSize == 12345;
                bool newer = parsed != null && UpdateChecker.IsNewer(parsed.Version);
                bool notNewerOnSame = !UpdateChecker.IsNewer(UpdateChecker.CurrentVersion);
                Out($"update-parse: current=v{UpdateChecker.CurrentVersion} ok={parseOk} newer={newer} same-not-newer={notNewerOnSame} (전부 True여야 정상)");

                // 실제 API 1회 — 저장소가 비공개인 동안은 404 → 자동 확인 경로는 조용히 null이어야 한다
                var real = await UpdateChecker.CheckAsync(manual: false, CancellationToken.None);
                Out($"update-check: result={(real == null ? "null" : "v" + real.Version)} (비공개 저장소/최신이면 null)");
            }

            // 토큰 추정 검증: 한글은 글자당 1, 영어는 4글자당 1, 한도는 ctx 8192에서 약 3천
            {
                int ko = LanguageMaps.EstimateTokens("안녕하세요");
                int en = LanguageMaps.EstimateTokens("Hello world!");
                int limit = LanguageMaps.MaxSourceTokens(8192);
                Out($"tokens: ko5={ko} en12={en} limit8192={limit} (5 / 3 / 3076이어야 정상)");
            }

            // 외부 서버 주소 정규화: LM Studio가 안내하는 ".../v1"을 붙여 넣어도 /v1/v1이 되지 않아야 한다
            Out($"url: '{LmStudioClient.NormalizeBaseUrl("localhost:1234/v1/")}' '{LmStudioClient.NormalizeBaseUrl("https://x.io/api")}'" +
                " (http://localhost:1234 / https://x.io/api여야 정상)");

            // 사용자 GGUF: Id에 파일 이름이 남고(Hy-MT 판별), 경로가 다르면 Id도 달라야 한다(엔진 재기동·Ollama 재등록)
            {
                var a = ModelCatalog.Custom(@"C:\models\Hy-MT3 7B.Q4_K_M.gguf");
                var b = ModelCatalog.Custom(@"D:\other\Hy-MT3 7B.Q4_K_M.gguf");
                bool named = a?.Id.StartsWith("custom-hy-mt3-7b.q4-k-m-") == true;
                Out($"custom-model: id={a?.Id} named={named} distinct={a?.Id != b?.Id} empty-null={ModelCatalog.Custom("") == null} (전부 True여야 정상)");
            }

            // 교체된 모델 Id: 이전 설정의 Hy-MT2는 Hy-MT3로, 목록에서 뺀 EXAONE·HyperCLOVA X는 Hy-MT3 1.8B로 옮겨지고, 다른 Id는 그대로여야 한다.
            // 설정 파일에 저장된 Id도 읽을 때 옮겨지고, 옮긴 사실(ReplacedModelId)이 남아야 한다 (교체 안내용). 어긋나면 종료 코드 1
            {
                string m7 = AppSettings.ReplacementModelId("hy-mt2-7b"), m18 = AppSettings.ReplacementModelId("hy-mt2-1.8b");
                string mEx = AppSettings.ReplacementModelId("exaone-3.5-2.4b"), mCl = AppSettings.ReplacementModelId("hyperclovax-seed-1.5b");
                bool inCatalog = ModelCatalog.Find(m7) != null && ModelCatalog.Find(m18) != null && ModelCatalog.Find(mEx) != null && ModelCatalog.Find(mCl) != null;
                string keep = AppSettings.ReplacementModelId("qwen3.5-4b");
                var loaded = AppSettings.FromJson("{\"EmbeddedModelId\":\"exaone-3.5-2.4b\"}");
                var loadedKeep = AppSettings.FromJson("{\"EmbeddedModelId\":\"qwen3.5-4b\"}");
                var loadedCl = AppSettings.FromJson("{\"EmbeddedModelId\":\"hyperclovax-seed-1.5b\"}");
                bool loadOk = loaded is { EmbeddedModelId: "hy-mt3-1.8b", ReplacedModelId: "exaone-3.5-2.4b" }
                              && loadedCl is { EmbeddedModelId: "hy-mt3-1.8b", ReplacedModelId: "hyperclovax-seed-1.5b" }
                              && loadedKeep is { EmbeddedModelId: "qwen3.5-4b", ReplacedModelId: "" };
                Out($"model-replace: {m7} {m18} {mEx} {mCl} in-catalog={inCatalog} keep={keep} " +
                    $"load={loaded.EmbeddedModelId}/{loaded.ReplacedModelId} load-cl={loadedCl.EmbeddedModelId}/{loadedCl.ReplacedModelId} load-ok={loadOk} " +
                    "(hy-mt3-7b hy-mt3-1.8b hy-mt3-1.8b hy-mt3-1.8b True / qwen3.5-4b / hy-mt3-1.8b/exaone-3.5-2.4b hy-mt3-1.8b/hyperclovax-seed-1.5b True여야 정상)");
                if (!(m7 == "hy-mt3-7b" && m18 == "hy-mt3-1.8b" && mEx == "hy-mt3-1.8b" && mCl == "hy-mt3-1.8b" && inCatalog && keep == "qwen3.5-4b" && loadOk))
                {
                    Out("SELFTEST FAILED: model-replace");
                    exitCode = 1;
                }
            }

            // llama.cpp 태그 비교 (업데이트 판정)
            Out($"llama-tag: newer={EmbeddedEngine.TagNumber("b10123") > EmbeddedEngine.TagNumber("b10066")} " +
                $"bad={EmbeddedEngine.TagNumber("latest")} current={EmbeddedEngine.Tag} (True / 0 / bNNNN이어야 정상)");

            // 다운로드 무결성 검증 (네트워크·모델 불필요): SHA256SUMS.txt 파서, 해시 비교, 파일 해시, 릴리스 API digest, 고정 해시.
            // 하나라도 어긋나면 종료 코드를 1로 만든다 — 릴리스 워크플로가 이 검사를 게이트로 쓴다.
            {
                bool allOk = true;
                bool Track(bool ok) { allOk &= ok; return ok; }

                string hA = new string('a', 64), hB = new string('B', 64), hBlow = hB.ToLowerInvariant();
                // release.yml이 만드는 형식: "<소문자 해시>  <파일명>" + CRLF. 변형(대문자 해시, '*' 표기, LF, BOM, 빈 줄)도 읽어야 한다
                string sums = $"{hA}  DeepTranslation.exe\r\n{hBlow}  DeepTranslation-Setup-9.9.9.exe\r\n";
                string sumsVariant = $"\uFEFF{hB} *DeepTranslation-Setup-9.9.9.exe\n\n{hA}  DeepTranslation.exe\n";
                bool sumsOk = Track(IntegrityCheck.FindSha256(sums, "DeepTranslation-Setup-9.9.9.exe") == hBlow
                    && IntegrityCheck.FindSha256(sums, "DeepTranslation.exe") == hA
                    && IntegrityCheck.FindSha256(sumsVariant, "DeepTranslation-Setup-9.9.9.exe") == hBlow);
                bool sumsMissing = Track(IntegrityCheck.FindSha256(sums, "Other.exe") == null
                    && IntegrityCheck.FindSha256(sums, "deeptranslation.exe") == null
                    && IntegrityCheck.FindSha256("", "DeepTranslation.exe") == null);
                // 형식 오류: 해시 길이 부족, 16진수 아님, 구분 공백 없음·3개 이상, '*' 여러 개, 같은 이름에 다른 해시 — 모두 항목 없음으로 처리해야 한다
                string badLines = $"{hA[..63]}  DeepTranslation.exe\n{new string('g', 64)}  DeepTranslation.exe\n{hA}DeepTranslation.exe\n";
                string dupLines = $"{hA}  DeepTranslation.exe\n{hB}  DeepTranslation.exe\n";
                bool sumsMalformed = Track(IntegrityCheck.FindSha256(badLines, "DeepTranslation.exe") == null
                    && IntegrityCheck.FindSha256(dupLines, "DeepTranslation.exe") == null
                    && IntegrityCheck.FindSha256($"{hA}   DeepTranslation.exe\n", "DeepTranslation.exe") == null
                    && IntegrityCheck.FindSha256($"{hA} **DeepTranslation.exe\n", "DeepTranslation.exe") == null);
                Out($"integrity-sums: ok={sumsOk} missing-null={sumsMissing} malformed-null={sumsMalformed} (전부 True여야 정상)");

                bool hashEqual = Track(IntegrityCheck.HashEquals(hA, hA));
                bool hashMismatch = Track(!IntegrityCheck.HashEquals(hA, hBlow));
                bool hashCase = Track(IntegrityCheck.HashEquals(hB, hBlow));
                bool hashBadFormat = Track(!IntegrityCheck.HashEquals(hA[..63], hA[..63]) && !IntegrityCheck.HashEquals(null, hA));
                Out($"integrity-hash: equal={hashEqual} mismatch-false={hashMismatch} case-insensitive={hashCase} bad-format-false={hashBadFormat} (전부 True여야 정상)");

                // 실제 파일: "abc"의 SHA-256 표준 값. 일치하면 파일이 남고, 불일치·해시 없음이면 지워져야 한다
                string tmp = Path.Combine(Path.GetTempPath(), $"dt-selftest-{Guid.NewGuid():N}.bin");
                try
                {
                    string abc = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
                    await File.WriteAllBytesAsync(tmp, "abc"u8.ToArray());
                    bool computed = Track(await IntegrityCheck.ComputeSha256Async(tmp, CancellationToken.None) == abc);
                    bool keeps = Track(await IntegrityCheck.VerifyAsync(tmp, abc.ToUpperInvariant(), CancellationToken.None) && File.Exists(tmp));
                    bool deletesOnMismatch = Track(!await IntegrityCheck.VerifyAsync(tmp, hA, CancellationToken.None) && !File.Exists(tmp));
                    await File.WriteAllBytesAsync(tmp, "abc"u8.ToArray());
                    bool deletesOnNoHash = Track(!await IntegrityCheck.VerifyAsync(tmp, null, CancellationToken.None) && !File.Exists(tmp));
                    Out($"integrity-file: sha256-abc={computed} match-keeps={keeps} mismatch-deletes={deletesOnMismatch} nohash-deletes={deletesOnNoHash} (전부 True여야 정상)");
                }
                finally { try { File.Delete(tmp); } catch { } }

                // 릴리스 API의 자산 digest: 정상 / digest 없음 / 형식 오류 / 자산 없음 / 깨진 JSON
                string relJson = $$"""
                    {"tag_name":"b1","assets":[
                      {"name":"a.zip","size":5,"digest":"sha256:{{hB}}"},
                      {"name":"nodigest.zip","size":7},
                      {"name":"baddigest.zip","size":9,"digest":"md5:abc"}]}
                    """;
                var dA = IntegrityCheck.FindAssetDigest(relJson, "a.zip");
                var dNone = IntegrityCheck.FindAssetDigest(relJson, "nodigest.zip");
                var dBad = IntegrityCheck.FindAssetDigest(relJson, "baddigest.zip");
                bool digestOk = Track(dA?.Sha256 == hBlow && dA?.Size == 5);
                bool digestNone = Track(dNone is { Sha256: null, Size: 7 });
                bool digestBad = Track(dBad is { Sha256: null });
                bool digestNoAsset = Track(IntegrityCheck.FindAssetDigest(relJson, "x.zip") == null);
                bool digestBroken = Track(IntegrityCheck.FindAssetDigest("{", "a.zip") == null);
                Out($"integrity-digest: ok={digestOk} nodigest-null={digestNone} baddigest-null={digestBad} noasset-null={digestNoAsset} " +
                    $"brokenjson-null={digestBroken} (전부 True여야 정상)");

                // 업데이트 릴리스: SHA256SUMS.txt 자산을 찾고, 없어도 업데이트 정보는 만들어져야 한다 (실패는 설치 시점)
                string updJson = """
                    {"tag_name":"v9.9.9","assets":[
                      {"name":"SHA256SUMS.txt","browser_download_url":"https://example.com/SHA256SUMS.txt","size":186},
                      {"name":"DeepTranslation-Setup-9.9.9.exe","browser_download_url":"https://example.com/Setup.exe","size":12345}]}
                    """;
                var updWith = UpdateChecker.ParseLatest(updJson);
                var updWithout = UpdateChecker.ParseLatest(updJson.Replace("SHA256SUMS.txt", "other.txt"));
                bool updName = Track(updWith?.InstallerName == "DeepTranslation-Setup-9.9.9.exe");
                bool updSumsUrl = Track(updWith?.SumsUrl == "https://example.com/SHA256SUMS.txt");
                bool updInstaller = Track(updWith?.InstallerUrl == "https://example.com/Setup.exe");
                bool updNoSums = Track(updWithout is { SumsUrl: "" } && updWithout.InstallerSize == 12345);
                Out($"update-sums: name={updName} url={updSumsUrl} installer={updInstaller} no-sums-still-parsed={updNoSums} (전부 True여야 정상)");

                // 기본 llama.cpp 태그의 고정값: DefaultTag가 고정 태그와 같은지, 해시 형식, 두 해시가 서로 다른지만 본다.
                // 값이 실제 릴리스의 digest·크기와 같은지는 여기서 알 수 없다 (그 대조는 release.yml의 "Check pinned engine hashes" 단계).
                var pinVulkan = EmbeddedEngine.PinnedAsset(EmbeddedEngine.DefaultTag, cpu: false);
                var pinCpu = EmbeddedEngine.PinnedAsset(EmbeddedEngine.DefaultTag, cpu: true);
                bool pinV = Track(pinVulkan is { Size: > 0 } pv && IntegrityCheck.IsSha256Hex(pv.Sha256));
                bool pinC = Track(pinCpu is { Size: > 0 } pc && IntegrityCheck.IsSha256Hex(pc.Sha256));
                bool pinDiff = Track(pinVulkan?.Sha256 != pinCpu?.Sha256); // 복사 실수로 같은 값이 두 번 들어가면 False
                bool pinOther = Track(EmbeddedEngine.PinnedAsset("b1", cpu: false) == null);
                Out($"engine-pin: tag={EmbeddedEngine.DefaultTag} vulkan={pinV} cpu={pinC} vulkan-differs-cpu={pinDiff} other-tag-null={pinOther} (전부 True여야 정상)");

                // 엔진 최신 빌드 선택: /releases/latest(v1.x)가 아니라 목록에서 bNNNN 중 최댓값을 고른다.
                // v1.x·draft·digest 없음·Vulkan zip 없음은 후보가 아니고, 후보가 하나도 없으면 "최신"이 아니라 예외여야 한다
                {
                    string Vk(string t) => $"llama-{t}-bin-win-vulkan-x64.zip";
                    string Rel(string tag, bool draft, string asset, string? digest) =>
                        "{\"tag_name\":\"" + tag + "\",\"draft\":" + (draft ? "true" : "false") + ",\"prerelease\":true,\"assets\":[{\"name\":\"" + asset
                        + "\",\"size\":1" + (digest != null ? ",\"digest\":\"" + digest + "\"" : "") + "}]}";
                    string dg = "sha256:" + hA;
                    string latestJson = "[" + string.Join(",",
                        Rel("v1.2.0", false, "nightly-tag.txt", null),            // 빌드가 아닌 릴리스
                        Rel("b99999", true, Vk("b99999"), dg),                     // draft
                        Rel("b20000", false, Vk("b20000"), null),                  // digest 없음
                        Rel("b19000", false, "llama-b19000-bin-win-cpu-x64.zip", dg), // Vulkan zip 없음
                        Rel("b12000", false, Vk("b12000"), dg),                    // 후보 중 최댓값
                        Rel("b10500", false, Vk("b10500"), dg)) + "]";
                    bool latestPicks = Track(EmbeddedEngine.SelectLatestTag(latestJson, 10066) == "b12000");
                    bool latestUpToDate = Track(EmbeddedEngine.SelectLatestTag(latestJson, 12000) == null
                        && EmbeddedEngine.SelectLatestTag(latestJson, 13000) == null);
                    bool NoCandidateThrows(string json)
                    {
                        try { EmbeddedEngine.SelectLatestTag(json, 10066); return false; }
                        catch (LmStudioException) { return true; }
                    }
                    bool latestThrows = Track(NoCandidateThrows("[]") && NoCandidateThrows("{}") && NoCandidateThrows("[")
                        && NoCandidateThrows("[" + Rel("v1.2.0", false, "nightly-tag.txt", null) + "]"));
                    bool tagFormat = Track(EmbeddedEngine.IsBuildTag("b10066") && EmbeddedEngine.IsBuildTag("b1")
                        && !EmbeddedEngine.IsBuildTag("v1.2.0") && !EmbeddedEngine.IsBuildTag("b") && !EmbeddedEngine.IsBuildTag("b12a")
                        && !EmbeddedEngine.IsBuildTag("b1\n") && !EmbeddedEngine.IsBuildTag("..\\b1") && !EmbeddedEngine.IsBuildTag("b1234567890")
                        && !EmbeddedEngine.IsBuildTag(null));
                    Out($"engine-latest: picks-max={latestPicks} up-to-date-null={latestUpToDate} no-candidate-throws={latestThrows} tag-format={tagFormat} (전부 True여야 정상)");
                }

                // 무결성 안내 문구: 두 언어 모두 있고 릴리스 페이지 주소가 들어가야 한다 (언어 설정은 검사 뒤 복원)
                string savedLang = UiText.Lang;
                try
                {
                    bool textOk = true;
                    foreach (var lang in new[] { "en", "ko" })
                    {
                        UiText.Lang = lang;
                        textOk &= UiText.Format("update.integrity.unavailable", UpdateChecker.ReleasesPageUrl).Contains(UpdateChecker.ReleasesPageUrl)
                               && UiText.Format("update.integrity.mismatch", UpdateChecker.ReleasesPageUrl).Contains(UpdateChecker.ReleasesPageUrl)
                               && UiText.Get("engine.integrity.mismatch") != "engine.integrity.mismatch";
                    }
                    UiText.Lang = "en";
                    string enSac = UiText.Get("engine.sac.blocked");
                    UiText.Lang = "ko";
                    bool sacDiffers = enSac != UiText.Get("engine.sac.blocked");
                    Track(textOk && sacDiffers);
                    Out($"integrity-text: both-languages={textOk} sac-differs={sacDiffers} (True / True여야 정상)");
                }
                finally { UiText.Lang = savedLang; }

                if (!allOk)
                {
                    Out("SELFTEST FAILED: integrity checks (위 integrity-/update-sums/engine-pin/engine-latest 줄에서 False를 확인)");
                    exitCode = 1;
                }
            }

            // 모델별 자동 설정: 내장 Id·Ollama "dt-"·사용자 GGUF·외부 서버 이름 모두 같은 프로필로 판별되어야 한다
            {
                string P(string m) => ModelProfile.For(m) is { } p
                    ? $"{p.Temperature}/{p.TopK?.ToString() ?? "-"}{(p.UserTurnPrompt ? "/user" : "")}"
                    : "null";
                Out($"profile: hy={P("dt-hy-mt3-7b")} qwen={P("qwen3.5-4b")} gemma={P("custom-gemma-4-e4b-it-q4-k-m-1a2b3c4d")} " +
                    $"removed={P("hyperclovax-seed-1.5b")}/{P("exaone-3.5-2.4b")} " +
                    "(0.7/20/user / 0.2/20 / 0.2/64 / null/null이어야 정상 — 목록에서 뺀 모델은 프로필이 없다)");
                string hyGloss = LanguageMaps.BuildHyMtPrompt("Korean", "LM Studio = LM Studio\nbad line", "Hello");
                Out($"hymt-terms: {hyGloss.StartsWith("Reference the following translations:\nLM Studio translates to LM Studio\n\nTranslate")} " +
                    $"plain={LanguageMaps.BuildHyMtPrompt("Korean", "", "Hello").StartsWith("Translate the following text into Korean.")} (True / True여야 정상)");
            }

            // 모델 선택 검사 (네트워크·모델 불필요): 프로필 판별, 카탈로그 고정 주소·해시, 받다 만 파일, 해시 검증, 퇴역 파일, RAM.
            // 하나라도 어긋나면 종료 코드를 1로 만든다.
            {
                bool allOk = true;
                bool Track(bool ok) { allOk &= ok; return ok; }

                // 자동 프로필: 붙어야 하는 이름과 붙으면 안 되는 이름. Qwen3.5 생각 끄기도 같은 함수(For)로 판별한다
                string F(string n) => ModelProfile.For(n) is { } p ? p.Family + (p.ThinkingOff ? "+nothink" : "") : "null";
                bool profileHit = Track(F("Hy-MT3-7B-Q4_K_M") == "Hy-MT" && F("qwen3.5-4b") == "Qwen3.5+nothink"
                    && F("Qwen3.5-4B-Q4_K_M.gguf") == "Qwen3.5+nothink" && F("Qwen3-4B-Instruct-2507-Q4_K_M.gguf") == "Qwen"
                    && F("gemma-4-E4B-it-Q4_K_M.gguf") == "Gemma" && F("Hunyuan_MT_7B.gguf") == "Hy-MT");
                bool profileMiss = Track(F("llama-3-8b") == "null" && F("my-translator-q4") == "null"
                    && F("hyperclovax-seed-text-instruct-1.5b-q4_k_m.gguf") == "null" && F("exaone-3.5-2.4b") == "null");
                // 카탈로그 모델은 Id와 파일 이름이 같은 결과여야 한다 (두 규칙이 갈리지 않음)
                bool idFileSame = Track(ModelCatalog.All.All(m => F(m.Id) == F(m.ProfileName)));
                // 사용자 GGUF: 40자로 잘린 Id가 아니라 파일 이름 전체로 판별한다 (잘린 Id에는 qwen3.5가 남지 않는다)
                var longCustom = ModelCatalog.Custom(@"C:\models\" + new string('x', 45) + "-Qwen3.5-4B-Q4_K_M.gguf")!;
                bool longName = Track(F(longCustom.ProfileName) == "Qwen3.5+nothink" && F(longCustom.Id) == "null");
                Out($"profile-match: hit={profileHit} miss={profileMiss} id-file-same={idFileSame} long-name={longName} (전부 True여야 정상)");

                // 카탈로그: 주소는 커밋 고정(resolve/<40자리 hex>/<파일>), SHA-256·크기·실행 메모리·출처·설명·태그가 모두 있어야 한다
                string savedLang = UiText.Lang;
                bool BothLanguages(string key)
                {
                    try
                    {
                        UiText.Lang = "en";
                        string en = UiText.Get(key);
                        UiText.Lang = "ko";
                        return en != key && UiText.Get(key) != key;
                    }
                    finally { UiText.Lang = savedLang; }
                }
                bool pinned = Track(ModelCatalog.All.All(m =>
                {
                    var seg = new Uri(m.Url).AbsolutePath.Split('/'); // "", 소유자, 저장소, "resolve", 커밋, 파일
                    return m.Url.StartsWith("https://huggingface.co/") && seg.Length == 6 && seg[3] == "resolve"
                           && seg[4].Length == 40 && seg[4].All(Uri.IsHexDigit) && seg[5] == m.FileName;
                }));
                bool hashes = Track(ModelCatalog.All.All(m => IntegrityCheck.IsSha256Hex(m.Sha256) && m.SizeBytes > 0)
                    && ModelCatalog.All.Select(m => m.Sha256).Distinct().Count() == ModelCatalog.All.Count);
                bool info = Track(ModelCatalog.All.All(m => m.RunGb > 0 && m.Source.Length > 0 && m.Tag.Length > 0
                    && BothLanguages("model.desc." + m.Id) && BothLanguages("model.tag." + m.Tag) && BothLanguages(m.LicenseKey)));
                bool defaultOk = Track(ModelCatalog.Find(new AppSettings().EmbeddedModelId) != null);
                Out($"catalog: count={ModelCatalog.All.Count} pinned={pinned} sha256={hashes} info={info} default={defaultOk} (5 / 전부 True여야 정상)");

                // 받다 만 파일(.part), 필요한 디스크 공간, 다운로드 후 해시 검증, 퇴역 파일 찾기 — 임시 폴더에서만 확인한다
                string dir = Path.Combine(Path.GetTempPath(), $"dt-selftest-{Guid.NewGuid():N}");
                try
                {
                    Directory.CreateDirectory(dir);
                    var fake = new ModelCatalog.ModelInfo("t", "T", Path.Combine(dir, "t.gguf"), "", 10, "license.apache");
                    await File.WriteAllBytesAsync(fake.PartPath, new byte[4]);
                    bool partial = Track(fake.PartialBytes == 4 && !fake.IsDownloaded && fake.RequiredDiskBytes == 6 + ModelCatalog.DiskMarginBytes);
                    await File.WriteAllBytesAsync(fake.PartPath, new byte[10]); // 다 받고 검증만 남은 조각은 공간이 더 필요 없다
                    bool partialFull = Track(fake.RequiredDiskBytes == 0);
                    Out($"model-partial: partial-4={partial} full-needs-0={partialFull} (전부 True여야 정상)");

                    // 다 받은 .part는 네트워크 없이 해시를 검증한 뒤 최종 이름이 된다. 해시가 다르면 .part를 지우고 실패한다.
                    // (주소는 쓰이지 않는다 — 쓰이면 연결 실패로 검사가 False가 된다)
                    string abc = "ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad";
                    string dest = Path.Combine(dir, "v.gguf");
                    await File.WriteAllBytesAsync(dest + ".part", "abc"u8.ToArray());
                    bool verifying = false;
                    await ModelDownloader.DownloadAsync("http://127.0.0.1:9/unused", dest, 3, null, CancellationToken.None,
                        abc, () => verifying = true);
                    bool verifiedMove = Track(verifying && File.Exists(dest) && !File.Exists(dest + ".part"));
                    File.Delete(dest);
                    await File.WriteAllBytesAsync(dest + ".part", "abc"u8.ToArray());
                    bool mismatchThrows = false;
                    try
                    {
                        await ModelDownloader.DownloadAsync("http://127.0.0.1:9/unused", dest, 3, null, CancellationToken.None,
                            new string('a', 64));
                    }
                    catch (IntegrityException) { mismatchThrows = true; }
                    bool mismatchDeletes = Track(mismatchThrows && !File.Exists(dest) && !File.Exists(dest + ".part"));
                    Out($"model-verify: match-moves={verifiedMove} mismatch-deletes={mismatchDeletes} (전부 True여야 정상)");

                    // 퇴역 파일: 목록의 정확한 이름(과 .part)만 찾고, 다른 .gguf와 사용자 GGUF가 가리키는 파일은 건드리지 않는다
                    foreach (string n in new[] { "Hy-MT2-7B-Q4_K_M.gguf", "Hy-MT2-1.8B-Q4_K_M.gguf.part",
                                 "EXAONE-3.5-2.4B-Instruct-Q4_K_M.gguf", "hyperclovax-seed-text-instruct-1.5b-q4_k_m.gguf",
                                 "Hy-MT2-7B-custom.gguf", "my-model.gguf" })
                        await File.WriteAllBytesAsync(Path.Combine(dir, n), new byte[1]);
                    var found = ModelCatalog.FindRetiredFiles(dir, new[] { "" }).Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal);
                    bool retiredExact = Track(found.SequenceEqual(new[]
                        { "EXAONE-3.5-2.4B-Instruct-Q4_K_M.gguf", "Hy-MT2-1.8B-Q4_K_M.gguf.part", "Hy-MT2-7B-Q4_K_M.gguf",
                          "hyperclovax-seed-text-instruct-1.5b-q4_k_m.gguf" }));
                    var kept = ModelCatalog.FindRetiredFiles(dir, new[] { Path.Combine(dir, "Hy-MT2-7B-Q4_K_M.gguf") });
                    bool retiredKeep = Track(kept.Count == 3 && kept.All(f => f.Name != "Hy-MT2-7B-Q4_K_M.gguf"));
                    // 퇴역 Id마다 카탈로그에 있는 후속 모델이 있어야 한다 (교체 안내·설정 이전)
                    bool retiredMapped = Track(ModelCatalog.Retired.All(r =>
                        ModelCatalog.Find(r.Id) == null && ModelCatalog.Find(AppSettings.ReplacementModelId(r.Id)) != null));
                    // 목록에서 뺀 모델(EXAONE·HyperCLOVA X)만 '제거' 안내를 쓰고, Hy-MT2는 '교체' 안내를 쓴다
                    bool removedFlag = Track(ModelCatalog.Retired.Where(r => r.Removed).Select(r => r.Id).SequenceEqual(new[] { "exaone-3.5-2.4b", "hyperclovax-seed-1.5b" })
                        && BothLanguages("model.removed") && BothLanguages("model.removed.reuse"));
                    Out($"model-retired: exact-names={retiredExact} keeps-custom={retiredKeep} mapped={retiredMapped} removed-flag={removedFlag} (전부 True여야 정상)");

                    // 받을 수 없는 실패(4xx, 408·429 제외)만 이어받기 대신 앱 업데이트를 안내한다. 드라이브 이름은 "C:" 형식
                    static System.Net.Http.HttpRequestException HttpFail(System.Net.HttpStatusCode c) => new("x", null, c);
                    bool unavailable = Track(ModelDownloader.IsUnavailable(HttpFail(System.Net.HttpStatusCode.NotFound))
                        && ModelDownloader.IsUnavailable(HttpFail(System.Net.HttpStatusCode.Forbidden))
                        && !ModelDownloader.IsUnavailable(HttpFail(System.Net.HttpStatusCode.TooManyRequests))
                        && !ModelDownloader.IsUnavailable(HttpFail(System.Net.HttpStatusCode.RequestTimeout))
                        && !ModelDownloader.IsUnavailable(HttpFail(System.Net.HttpStatusCode.InternalServerError))
                        && !ModelDownloader.IsUnavailable(new IOException("x")));
                    bool driveName = Track(ModelCatalog.ModelsDriveFreeSpace() is not { } drive || !drive.Drive.EndsWith('\\'));
                    Out($"download-errors: unavailable-4xx={unavailable} drive-name={driveName} (전부 True여야 정상)");
                }
                finally { try { Directory.Delete(dir, recursive: true); } catch { } }

                // PC RAM (메모리 경고용): GlobalMemoryStatusEx 값. GC 한도는 작업 개체 제한이 없으면 같은 값이다 (참고용 출력)
                long ram = ModelCatalog.TotalPhysicalMemoryBytes();
                bool ramOk = Track(ram > 0);
                Out($"ram: physical={ModelCatalog.GbText(ram)} gc-limit={ModelCatalog.GbText(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes)} " +
                    $"ok={ramOk} (ok=True여야 정상)");

                // 렌더 스모크(--with-render-smoke를 줄 때만): 첫 실행 설정 창을 임시 폴더에 PNG로 그리고, [다운로드]·진행 문구가 스크롤 없이 보이는지 확인한다
                // (모델 폴더는 임시 폴더로, 설정은 메모리에서만 바꿨다가 되돌린다).
                // 기본 자체 검사에서 빼는 이유: 릴리스 CI(--selftest --no-llm)의 러너는 글꼴·데스크톱 세션이 달라 화면 렌더 결과를 보장할 수 없다.
                // 인자 이름이 'render'로 시작하면 OnStartup의 렌더 분기(오타 방지)로 가므로 '--with-'를 붙인다
                if (args.Contains("--with-render-smoke"))
                {
                    string renderDir = Path.Combine(Path.GetTempPath(), $"dt-selftest-render-{Guid.NewGuid():N}");
                    try
                    {
                        Directory.CreateDirectory(renderDir);
                        var (png, downloadVisible) = UiRenderer.SmokeFirstRun(renderDir);
                        Track(png);
                        Track(downloadVisible);
                        // 렌더 인자 오타도 렌더 분기로 가야 한다 (정상 시작은 시작 프로그램 레지스트리를 바꾼다). 일반 문장 인자는 해당 없음
                        bool typoGuard = Track(UiRenderer.IsRequested(new[] { "--render-ui", "x" }) && UiRenderer.IsRequested(new[] { "--render_ui" })
                            && UiRenderer.IsRequested(new[] { "-RenderUI" }) && UiRenderer.IsRequested(new[] { "/render-ui" })
                            && !UiRenderer.IsRequested(new[] { "--selftest", "render this" }) && !UiRenderer.IsRequested(new[] { "--autostart" })
                            && !UiRenderer.IsRequested(new[] { "--selftest", "--no-llm", "--with-render-smoke" }));
                        Out($"render-smoke: png={png} download-visible={downloadVisible} typo-guard={typoGuard} (전부 True여야 정상)");
                    }
                    finally { try { Directory.Delete(renderDir, recursive: true); } catch { } }
                }

                if (!allOk)
                {
                    Out("SELFTEST FAILED: model checks (위 profile-match/catalog/model-partial/model-verify/model-retired/download-errors/ram/render-smoke 줄에서 False를 확인)");
                    exitCode = 1;
                }
            }

            // 번역 경로 검사 (네트워크·모델 불필요): 응답 종료 판정, 실제 서버 형태의 SSE, 잘림 안내 문구, 유휴 종료 조건, 요청 진행 상태, 자동 모델 캐시, 계측 계산, 복사 확인 문구.
            // 하나라도 어긋나면 종료 코드를 1로 만든다
            if (!await TranslationPathCheck.RunAsync(Out))
            {
                Out("SELFTEST FAILED: translation path checks (위 stream-/cut-wording/remember-model/idle-guard/request-plan/auto-model-key/pair-perf/copy-notice/incomplete-text 줄에서 False를 확인)");
                exitCode = 1;
            }

            // --model <id>: 설정 파일을 건드리지 않고 내장 모델을 바꿔 검증한다 (모델별 회귀 확인용)
            // --target <표시명>: 대상 언어를 바꿔 검증한다 (예: --target 영어)
            int targetIdx = Array.IndexOf(args, "--target");
            if (targetIdx >= 0 && targetIdx + 1 < args.Length) settings.TargetLanguage = args[targetIdx + 1];

            int modelIdx = Array.IndexOf(args, "--model");
            if (modelIdx >= 0 && modelIdx + 1 < args.Length)
            {
                settings.EngineMode = "Embedded";
                settings.EmbeddedModelId = args[modelIdx + 1];
            }

            // --no-llm: 모델 로드(JIT)를 유발하지 않고 UI·파싱 검증만 수행
            if (args.Contains("--no-llm"))
            {
                Out("selftest done (LLM 호출 생략)");
            }
            else if (args.Contains("--pairs"))
            {
                // 모델 회귀 케이스: EN→KO, KO→EN 고정 문장 (마커·대상 언어·되받아쓰기 여부 확인)
                Out($"engine: {settings.EngineMode} ({settings.EmbeddedModelId})");
                var service = new TranslationService();
                foreach (var text in new[]
                {
                    "Local LLMs make private, offline translation possible.",
                    "이 문서는 내부 검토용이며 외부에 공유하지 마십시오.",
                })
                {
                    string last = "";
                    var sw = System.Diagnostics.Stopwatch.StartNew();
                    // 시간 계측은 TranslationService 콜백을 감싸서 한다 (제품 경로에는 선택 콜백 호출 한 줄만 있다)
                    var perf = new PairPerf();
                    var result = await service.TranslateAsync(settings, text, perf.WrapText(t => last = t), CancellationToken.None,
                        bypassCache: true, onStatus: perf.OnStatus, onRawDelta: perf.OnRawDelta);
                    perf.Finish();
                    Out($"pair: [{result.TargetDisplay}] {sw.Elapsed.TotalSeconds:0.0}s model={result.Model}");
                    Out($"  src: {text}");
                    Out($"  out: {last}");
                    // 서버 메모리 피크는 내장 llama.cpp일 때만 읽는다 (Ollama는 자식 프로세스까지 봐야 해서 n/a)
                    long? peakMb = settings.EngineMode == "Embedded" && !OllamaEngine.UseOllamaBackend
                        ? EmbeddedEngine.PeakWorkingSetMegabytes() : null;
                    Out($"  perf: {perf.Format(last.Length, peakMb)}");
                    var end = result.Outcome;
                    Out($"  end: {result.End} finish_reason={end?.FinishReason ?? "none"} done={end?.DoneReceived.ToString() ?? "n/a"} bad-chunks={end?.BadChunks.ToString() ?? "n/a"}");
                }
            }
            else
            {
                string text = "Local LLMs make private, offline translation possible.";
                int idx = Array.IndexOf(args, "--selftest");
                if (idx >= 0 && idx + 1 < args.Length && !args[idx + 1].StartsWith("--"))
                    text = args[idx + 1];

                // 모델 목록 조회는 LM Studio 모드에서만 의미가 있다 (내장 모드는 엔진이 직접 기동)
                if (settings.EngineMode == "LmStudio")
                {
                    var client = new LmStudioClient();
                    Out($"server: {LmStudioClient.NormalizeBaseUrl(settings.ServerUrl)}");
                    var models = await client.GetModelsAsync(settings.ServerUrl, CancellationToken.None, apiKey: settings.ApiKey);
                    Out("models: " + string.Join(" | ", models));
                }
                else
                {
                    Out($"engine: embedded ({settings.EmbeddedModelId})");
                }

                var service = new TranslationService();
                string last = "";
                var result = await service.TranslateAsync(settings, text, t => last = t, CancellationToken.None);
                Out($"model-used: {result.Model}");
                Out($"target: {result.TargetDisplay}");
                Out($"source: {text}");
                Out($"translation: {last}");

                // 동일 요청 재호출 — LLM을 다시 부르지 않고 캐시로 응답해야 한다
                var sw2 = System.Diagnostics.Stopwatch.StartNew();
                var second = await service.TranslateAsync(settings, text, _ => { }, CancellationToken.None);
                Out($"repeat-call: fromCache={second.FromCache} elapsed={sw2.ElapsedMilliseconds}ms (fromCache=True여야 정상)");

                // bypassCache=true는 캐시를 무시하고 새로 생성해야 한다
                var third = await service.TranslateAsync(settings, text, _ => { }, CancellationToken.None, bypassCache: true);
                Out($"regen-call: fromCache={third.FromCache} (False여야 정상)");
            }
        }
        catch (Exception ex)
        {
            Out("SELFTEST FAILED: " + ex.Message);
            exitCode = 1;
        }

        int outIdx = Array.IndexOf(args, "--out");
        if (outIdx >= 0 && outIdx + 1 < args.Length)
        {
            try { File.WriteAllText(args[outIdx + 1], log.ToString()); } catch { }
        }
        Shutdown(exitCode);
    }
}
