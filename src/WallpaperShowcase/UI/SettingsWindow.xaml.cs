using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using Microsoft.Win32;
using WallpaperShowcase.Core;
using WallpaperShowcase.Interop;

namespace WallpaperShowcase.UI;

public partial class SettingsWindow : Window
{
    private static readonly int[] IdleSteps = { 1, 2, 3, 5, 10, 15, 20, 30, 45, 60 };
    private static readonly (string Value, string Label)[] FontChoices =
    {
        ("Segoe UI Variable Display", "Segoe UI Display"),
        ("Segoe UI Light", "Segoe UI Light"),
        ("Cascadia Mono", "Cascadia Mono"),
        ("Georgia", "Georgia Serif"),
    };
    private static readonly (string Value, string Label)[] FadeChoices =
    {
        ("Instant", "Instant"),
        ("Smooth", "Smooth"),
        ("Cinematic", "Cinematic"),
    };

    private static readonly CubicEase EaseOutCubic = CreateFrozenEase();
    private static readonly SolidColorBrush StrengthOffBrush = FrozenBrush(Color.FromRgb(0x34, 0x39, 0x42));

    private static CubicEase CreateFrozenEase()
    {
        var e = new CubicEase { EasingMode = EasingMode.EaseOut };
        e.Freeze();
        return e;
    }

    private readonly AppSettings _settings = AppSettings.Load();
    private readonly AppIpc.StatusReader _statusReader = new();
    private readonly DispatcherTimer _statusTimer;
    private readonly DispatcherTimer _rehideNewTimer;
    private readonly DispatcherTimer _rehideConfirmTimer;
    private readonly DispatcherTimer _sameCheckDebounce;
    private readonly DispatcherTimer _deferredSaveTimer;
    private readonly DispatcherTimer _toastTimer;
    private readonly UserPreferenceChangedEventHandler _prefHandler;

    private UpdateInfo? _availableUpdate;
    private bool _loading = true;
    private bool _helloAvailable;
    private bool _helloChecked;
    private bool _startupEnabled;
    private bool _syncingQuick;
    private bool _explicitCloseToTray;
    private bool _pendingDeferredSave;
    private bool _pendingPowerRefresh;
    private ShortcutRecorderControl? _activeRecorder;
    private bool _switchingRecorder;
    private bool _hotkeysSuspended;
    private HwndSource? _hwndSource;
    private long _suppressSysMenuUntilTick;
    private string _activePage = "overview";
    private string _lastLiveStatus = "";

    // Cached clock preview state to avoid redundant 500ms UI updates / allocations
    private string _cachedClockFontName = "";
    private FontFamily? _cachedClockFontFamily;
    private string _lastClockRenderKey = "";

    // Password form state (Part 1)
    private bool _editingPassword;
    private bool _savingPassword;
    private bool _newTouched;
    private bool _confirmTouched;
    private bool _sameAsSaved;
    private bool _checkingSaved;
    private int _sameCheckGen;
    private string _lastNewFeedbackKey = "";
    private string _lastConfirmFeedbackKey = "";
    private PasswordSnapshot? _undoPasswordSnapshot;

    // Frame-rate-independent smooth scrolling (60/120/144 Hz) & responsive breakpoint cache
    private readonly Stopwatch _scrollSw = new();
    private double _scrollTarget;
    private bool _smoothScrolling;
    private bool? _lastCompactSidebar;
    private bool? _lastCompactPad;
    private bool? _lastTwoCol;
    private int _toastGen;
    private int _powerCheckGen;
    private readonly Dictionary<string, int> _sectionAnimGen = new();

    private AppSettings S => _settings;

    private Brush BrushSuccess => (Brush)FindResource("Brush.Success");
    private Brush BrushWarning => (Brush)FindResource("Brush.Warning");
    private Brush BrushError => (Brush)FindResource("Brush.Error");
    private Brush BrushAccent => (Brush)FindResource("Brush.Accent");
    private Brush BrushTextPrimary => (Brush)FindResource("Brush.TextPrimary");
    private Brush BrushTextSecondary => (Brush)FindResource("Brush.TextSecondary");
    private Brush BrushTextMuted => (Brush)FindResource("Brush.TextMuted");

    private Geometry IconCheckCircle => (Geometry)FindResource("Icon.CheckCircle");
    private Geometry IconAlertTriangle => (Geometry)FindResource("Icon.AlertTriangle");
    private Geometry IconXCircle => (Geometry)FindResource("Icon.XCircle");
    private Geometry IconInfo => (Geometry)FindResource("Icon.Info");

    public SettingsWindow()
    {
        InitializeComponent();

        _prefHandler = (_, _) => Dispatcher.BeginInvoke(() =>
        {
            WinTheme.ApplyDarkAppChrome(new WindowInteropHelper(this).Handle);
            ApplyAccentTheme();
        });

        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _statusTimer.Tick += (_, _) => OnStatusTick();

        // Auto re-hide password eye toggles after 10 seconds (Part 1A)
        _rehideNewTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _rehideNewTimer.Tick += (_, _) => { _rehideNewTimer.Stop(); RevealNewBtn.IsChecked = false; };

        _rehideConfirmTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        _rehideConfirmTimer.Tick += (_, _) => { _rehideConfirmTimer.Stop(); RevealConfirmBtn.IsChecked = false; };

        // Debounced async check so PBKDF2 never stutters typing while verifying password != saved
        _sameCheckDebounce = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(180) };
        _sameCheckDebounce.Tick += (_, _) => { _sameCheckDebounce.Stop(); _ = RunSameAsSavedCheckAsync(); };

        // Debounced save for smooth 144 Hz slider dragging without synchronous disk I/O per tick
        _deferredSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _deferredSaveTimer.Tick += (_, _) => FlushDeferredSave();

        _toastTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3.5) };
        _toastTimer.Tick += (_, _) => HideToast();

        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            WinTheme.ApplyDarkAppChrome(hwnd);
            _hwndSource = HwndSource.FromHwnd(hwnd);
            _hwndSource?.AddHook(WndProcHook);
        };
        Activated += (_, _) => UpdateCapsLockIndicator();
        Deactivated += (_, _) => CancelCapture();
        Loaded += OnLoaded;
        Closed += (_, _) =>
        {
            if (_hwndSource != null)
            {
                _hwndSource.RemoveHook(WndProcHook);
                _hwndSource = null;
            }
            CancelCapture();
            EnsureHotkeysResumed();
            StopSmoothScroll();
            _statusTimer.Stop();
            _rehideNewTimer.Stop();
            _rehideConfirmTimer.Stop();
            _sameCheckDebounce.Stop();
            _deferredSaveTimer.Stop();
            _toastTimer.Stop();
            _statusReader.Dispose();
            _undoPasswordSnapshot = null;
            SystemEvents.UserPreferenceChanged -= _prefHandler;
        };
        SystemEvents.UserPreferenceChanged += _prefHandler;
    }

    // ---- Lifecycle & Accent ------------------------------------------------

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loading = true;
        if (SystemParameters.ClientAreaAnimation)
        {
            Opacity = 0;
            BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = EaseOutCubic });
        }

        ApplyAccentTheme();
        GeneralVersionTitle.Text = $"Wallpaper Showcase {UpdateChecker.CurrentVersionDisplay}";

        // General & Automation & Appearance controls
        CloseToTrayCheck.IsChecked = S.CloseToTrayOnClose;
        AutoLockCheck.IsChecked = S.AutoLockEnabled;
        FullscreenCheck.IsChecked = S.SkipWhenFullscreen;
        VideoBusyCheck.IsChecked = S.SkipWhenVideoOrBusy;
        AudioCheck.IsChecked = S.SkipWhenAudioPlaying;
        CountdownCheck.IsChecked = S.ShowPreLockCountdown;
        HideNotificationsCheck.IsChecked = S.HideNotificationsWhileLocked;
        BatteryGuardCheck.IsChecked = S.BatteryGuardEnabled;
        PluggedInOnlyCheck.IsChecked = S.KeepAwakeOnlyWhenPluggedIn;
        AmbientClockCheck.IsChecked = S.ShowAmbientClock;
        Clock24HourCheck.IsChecked = S.ClockUse24Hour;
        ClockSecondsCheck.IsChecked = S.ClockShowSeconds;
        ClockOpacitySlider.Value = S.ClockOpacity;
        ClockOpacityLabel.Text = $"{S.ClockOpacity}%";

        IdleSlider.Value = IdleMinutesToIndex(S.IdleMinutes);
        IdleValueLabel.Text = FormatMinutes(S.IdleMinutes);

        SelectAttemptsRadio(S.MaxAttempts);
        SelectBatteryRadio(S.BatteryGuardPercent);
        SelectClockSizeRadio(S.ClockSize);
        SelectCornerHotspot(S.ClockCorner);
        FillStrings(ClockFontCombo, FontChoices, S.ClockFont);
        FillStrings(FadeSpeedCombo, FadeChoices, S.FadeSpeed);

        InitializeShortcutRecorders();
        ShortcutRecorderControl.PopulateKeycaps(HeroShortcutHint, S.ShowcaseHotkey, this, compact: true);

        // Load actual Windows wallpaper miniature on a background thread so UI opens instantly
        _ = LoadWallpaperPreviewAsync();

        _editingPassword = !S.HasPassword;
        UpdatePasswordSectionMode();
        UpdateCapsLockIndicator();
        RevalidatePasswordForm(triggerSameCheck: false);
        UpdateEnabledState(animate: false);
        UpdateClockPreviews();
        _ = RefreshPowerAsync();
        RefreshOverviewAndFooter();
        RefreshLiveStatus();
        _statusTimer.Start();

        var (helloOk, helloMsg) = await WindowsHello.GetAvailabilityAsync();
        if (!IsLoaded) return;
        _helloAvailable = helloOk;
        _helloChecked = true;
        HelloAvailIcon.Content = helloOk ? IconCheckCircle : IconAlertTriangle;
        HelloAvailIcon.Foreground = helloOk ? BrushSuccess : BrushWarning;
        HelloAvailText.Text = helloMsg;
        HelloAvailText.Foreground = helloOk ? BrushTextSecondary : BrushWarning;
        SecHelloHeaderSub.Text = helloOk ? "Ready (fingerprint / PIN)" : "Unavailable";

        _startupEnabled = await Task.Run(StartupManager.IsEnabled);
        if (!IsLoaded) return;
        StartupCheck.IsChecked = _startupEnabled;
        _loading = false;

        RefreshOverviewAndFooter();
        _ = CheckUpdatesAsync(silent: true);
    }

    private async Task LoadWallpaperPreviewAsync()
    {
        var img = await Task.Run(WallpaperPreview.TryLoadCurrentWallpaper);
        if (img != null && IsLoaded)
        {
            OvWallpaperImage.Source = img;
            AppWallpaperImage.Source = img;
        }
    }

    private void ApplyAccentTheme()
    {
        // Always adapt automatically to the user's Windows accent color
        System.Drawing.Color c = WinTheme.Accent;

        // Ensure accent stays crisp on dark surfaces
        if (WinTheme.RelativeLuminance(c) < 0.14)
            c = WinTheme.Shade(c, 0.28);

        var hover = WinTheme.Shade(c, 0.18);
        var pressed = WinTheme.Shade(c, -0.14);
        // WCAG AA foreground: dark text on bright accents, pure white on deeper accents
        var fg = WinTheme.RelativeLuminance(c) > 0.34
            ? Color.FromRgb(0x0D, 0x13, 0x18)
            : Color.FromRgb(0xFF, 0xFF, 0xFF);

        var res = Application.Current.Resources;
        res["Brush.Accent"] = FrozenBrush(Color.FromRgb(c.R, c.G, c.B));
        res["Brush.AccentHover"] = FrozenBrush(Color.FromRgb(hover.R, hover.G, hover.B));
        res["Brush.AccentPressed"] = FrozenBrush(Color.FromRgb(pressed.R, pressed.G, pressed.B));
        res["Brush.AccentSubtle"] = FrozenBrush(Color.FromArgb(0x1F, c.R, c.G, c.B));
        res["Brush.AccentForeground"] = FrozenBrush(fg);
    }

    private static SolidColorBrush FrozenBrush(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }

    private void Window_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (PageHost == null || OverviewGrid == null) return;
        double w = ActualWidth;

        bool compactSidebar = w < 780;
        if (_lastCompactSidebar != compactSidebar && SidebarCol != null)
        {
            _lastCompactSidebar = compactSidebar;
            SidebarCol.Width = new GridLength(compactSidebar ? 214 : 228);
        }

        bool compactPad = w < 820;
        if (_lastCompactPad != compactPad)
        {
            _lastCompactPad = compactPad;
            PageHost.Margin = compactPad ? new Thickness(20, 4, 20, 28) : new Thickness(28, 4, 28, 32);
            StickyHeaderBar.Padding = compactPad ? new Thickness(20, 14, 20, 12) : new Thickness(28, 18, 28, 14);
        }

        bool twoCol = w >= 980;
        if (_lastTwoCol != twoCol)
        {
            _lastTwoCol = twoCol;
            OvColGap.Width = new GridLength(twoCol ? 20 : 0);
            OvColRight.Width = twoCol ? new GridLength(278) : new GridLength(0);
            Grid.SetColumn(OverviewRight, twoCol ? 2 : 0);
            Grid.SetRow(OverviewRight, twoCol ? 0 : 1);
        }
    }

    private void Window_Closing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        CancelCapture();
        EnsureHotkeysResumed();
        FlushDeferredSave();
        if (!_explicitCloseToTray && !S.CloseToTrayOnClose)
            AppIpc.Signal(AppIpc.QuitDaemonEvent);
    }

    // ---- Navigation & Sticky Header ----------------------------------------

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (!IsLoaded) return;
        CancelCapture();

        string page = sender switch
        {
            var s when s == NavOverview => "overview",
            var s when s == NavGeneral => "general",
            var s when s == NavSecurity => "security",
            var s when s == NavAutomation => "automation",
            var s when s == NavAppearance => "appearance",
            var s when s == NavDiagnostics => "diagnostics",
            _ => "overview",
        };
        ShowPage(page);
    }

    private void NavigateTo(RadioButton nav)
    {
        if (nav.IsChecked != true) nav.IsChecked = true;
        else Nav_Checked(nav, new RoutedEventArgs());
    }

    private void ShowPage(string key)
    {
        if (_activePage == key) return;
        _activePage = key;

        PageOverview.Visibility = key == "overview" ? Visibility.Visible : Visibility.Collapsed;
        PageGeneral.Visibility = key == "general" ? Visibility.Visible : Visibility.Collapsed;
        PageSecurity.Visibility = key == "security" ? Visibility.Visible : Visibility.Collapsed;
        PageAutomation.Visibility = key == "automation" ? Visibility.Visible : Visibility.Collapsed;
        PageAppearance.Visibility = key == "appearance" ? Visibility.Visible : Visibility.Collapsed;
        PageDiagnostics.Visibility = key == "diagnostics" ? Visibility.Visible : Visibility.Collapsed;

        (StickyPageTitle.Text, StickyPageSubtitle.Text) = key switch
        {
            "overview" => ("Overview", "Lock your PC to show your wallpaper and monitor protection status."),
            "general" => ("General", "Startup behavior, system tray preferences, and updates."),
            "security" => ("Security", "Manage your unlock password, shortcuts, Windows Hello, and lock safety."),
            "automation" => ("Automation", "Configure Lock when away, pause presets, notification privacy, and battery guard."),
            "appearance" => ("Appearance", "Customize the ambient clock overlay and transition pacing."),
            _ => ("Diagnostics", "Inspect Windows power settings and Wallpaper Engine recommendations."),
        };

        StopSmoothScroll();
        ContentScroll.ScrollToTop();
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() => ContentScroll.ScrollToTop()));

        var active = key switch
        {
            "overview" => (UIElement)PageOverview,
            "general" => PageGeneral,
            "security" => PageSecurity,
            "automation" => PageAutomation,
            "appearance" => PageAppearance,
            _ => PageDiagnostics,
        };

        if (key is "overview" or "appearance") UpdateClockPreviews();

        if (SystemParameters.ClientAreaAnimation)
        {
            var tt = active.RenderTransform as TranslateTransform;
            if (tt == null) { tt = new TranslateTransform(); active.RenderTransform = tt; }
            active.BeginAnimation(OpacityProperty, new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(145)) { EasingFunction = EaseOutCubic });
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(6.0, 0.0, TimeSpan.FromMilliseconds(145)) { EasingFunction = EaseOutCubic });
            StickyPageTitle.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 1.0, TimeSpan.FromMilliseconds(130)) { EasingFunction = EaseOutCubic });
            StickyPageSubtitle.BeginAnimation(OpacityProperty, new DoubleAnimation(0.55, 1.0, TimeSpan.FromMilliseconds(130)) { EasingFunction = EaseOutCubic });
        }
        else
        {
            active.BeginAnimation(OpacityProperty, null);
            active.Opacity = 1.0;
        }
    }

    private void GoGeneral_Click(object sender, RoutedEventArgs e) => NavigateTo(NavGeneral);
    private void GoAutomation_Click(object sender, RoutedEventArgs e) => NavigateTo(NavAutomation);
    private void GoAppearance_Click(object sender, RoutedEventArgs e) => NavigateTo(NavAppearance);

    private void GoSecurityPassword_Click(object sender, RoutedEventArgs e)
    {
        NavigateTo(NavSecurity);
        SetSectionExpanded("pw", true);
        if (!S.HasPassword)
        {
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(() =>
            {
                if (RevealNewBtn.IsChecked == true) NewPasswordVisible.Focus();
                else NewPassword.Focus();
            }));
        }
    }

    private void GoSecurityHello_Click(object sender, RoutedEventArgs e)
    {
        NavigateTo(NavSecurity);
        SetSectionExpanded("hello", true);
    }

    // ---- Collapsible Sections (Security & Diagnostics) ---------------------

    private void ToggleSection_Click(object sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string tag })
        {
            var body = GetSectionBody(tag);
            if (body != null) SetSectionExpanded(tag, body.Visibility != Visibility.Visible);
        }
    }

    private FrameworkElement? GetSectionBody(string tag) => tag switch
    {
        "pw" => SecPwBody,
        "shortcuts" => SecShortcutsBody,
        "hello" => SecHelloBody,
        "attempts" => SecAttemptsBody,
        "diag" => DiagBody,
        _ => null,
    };

    private RotateTransform? GetSectionChevron(string tag) => tag switch
    {
        "pw" => SecPwChevron,
        "shortcuts" => SecShortcutsChevron,
        "hello" => SecHelloChevron,
        "attempts" => SecAttemptsChevron,
        "diag" => DiagChevron,
        _ => null,
    };

    private void SetSectionExpanded(string tag, bool expanded)
    {
        var body = GetSectionBody(tag);
        var chev = GetSectionChevron(tag);
        if (body == null || chev == null) return;

        int gen = _sectionAnimGen.TryGetValue(tag, out int prev) ? prev + 1 : 1;
        _sectionAnimGen[tag] = gen;

        double target = expanded ? 180 : 0;
        if (!SystemParameters.ClientAreaAnimation)
        {
            chev.BeginAnimation(RotateTransform.AngleProperty, null);
            chev.Angle = target;
            body.BeginAnimation(OpacityProperty, null);
            body.Opacity = 1.0;
            body.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
            return;
        }

        chev.BeginAnimation(RotateTransform.AngleProperty,
            new DoubleAnimation(target, TimeSpan.FromMilliseconds(160)) { EasingFunction = EaseOutCubic });

        if (expanded)
        {
            body.Visibility = Visibility.Visible;
            var tt = body.RenderTransform as TranslateTransform;
            if (tt == null) { tt = new TranslateTransform(); body.RenderTransform = tt; }
            body.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = EaseOutCubic });
            tt.BeginAnimation(TranslateTransform.YProperty,
                new DoubleAnimation(-4.0, 0.0, TimeSpan.FromMilliseconds(160)) { EasingFunction = EaseOutCubic });
        }
        else if (body.Visibility == Visibility.Visible)
        {
            var fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(110)) { EasingFunction = EaseOutCubic };
            fadeOut.Completed += (_, _) =>
            {
                if (_sectionAnimGen.TryGetValue(tag, out int cur) && cur == gen)
                    body.Visibility = Visibility.Collapsed;
            };
            body.BeginAnimation(OpacityProperty, fadeOut);
        }
    }

    // ---- Frame-Rate-Independent Smooth Scrolling (60/120/144 Hz + touchpad) -

    private void ContentScroll_PreviewMouseDown(object sender, MouseButtonEventArgs e) => StopSmoothScroll();

    private void ContentScroll_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (ContentScroll.ScrollableHeight <= 0 || !SystemParameters.ClientAreaAnimation) return;
        e.Handled = true;

        // Precision laptop touchpads emit frequent small deltas (< 60): apply directly for zero-latency tracking.
        if (Math.Abs(e.Delta) < 60)
        {
            StopSmoothScroll();
            double next = Math.Clamp(ContentScroll.VerticalOffset - e.Delta * 0.95, 0, ContentScroll.ScrollableHeight);
            ContentScroll.ScrollToVerticalOffset(next);
            return;
        }

        double baseOffset = _smoothScrolling ? _scrollTarget : ContentScroll.VerticalOffset;
        _scrollTarget = Math.Clamp(baseOffset - e.Delta * 0.95, 0, ContentScroll.ScrollableHeight);
        if (!_smoothScrolling)
        {
            _smoothScrolling = true;
            _scrollSw.Restart();
            CompositionTarget.Rendering += OnSmoothScrollFrame;
        }
    }

    private void OnSmoothScrollFrame(object? sender, EventArgs e)
    {
        double dt = Math.Clamp(_scrollSw.Elapsed.TotalSeconds, 0.001, 0.05);
        _scrollSw.Restart();

        double current = ContentScroll.VerticalOffset;
        double diff = _scrollTarget - current;
        if (Math.Abs(diff) < 0.15)
        {
            ContentScroll.ScrollToVerticalOffset(_scrollTarget);
            StopSmoothScroll();
            return;
        }
        // Exponential decay: feels crisp and identically silky across 60 Hz, 120 Hz, and 144 Hz displays.
        double factor = 1.0 - Math.Exp(-18.0 * dt);
        ContentScroll.ScrollToVerticalOffset(current + diff * factor);
    }

    private void StopSmoothScroll()
    {
        if (!_smoothScrolling) return;
        _smoothScrolling = false;
        _scrollSw.Stop();
        CompositionTarget.Rendering -= OnSmoothScrollFrame;
    }

    // ---- Live Status, Overview, Checklist & Footer -------------------------

    private void OnStatusTick()
    {
        RefreshLiveStatus();
        if (_activePage is "overview" or "appearance") UpdateClockPreviews();
    }

    private void RefreshLiveStatus()
    {
        string live = _statusReader.Read();
        if (live == _lastLiveStatus) return;
        _lastLiveStatus = live;
        UpdateHeroAndFooterStatus();
    }

    private void UpdateHeroAndFooterStatus()
    {
        bool hasPw = S.HasPassword;
        StartButton.IsEnabled = hasPw;
        StartButton.ToolTip = hasPw
            ? $"Lock PC and show wallpaper ({S.ShowcaseHotkey})"
            : "Set an unlock password on the Security page first";

        string statusLine;
        if (!hasPw)
        {
            statusLine = "PC not protected · set an unlock password";
            HeroSubText.Text = "Add a password on the Security page to enable Show Wallpaper and Lock when away.";
        }
        else if (!S.AutoLockEnabled)
        {
            statusLine = "Lock when away is off · ready anytime";
            HeroSubText.Text = $"Press {S.ShowcaseHotkey} or click Show Wallpaper whenever you step away.";
        }
        else if (_lastLiveStatus.StartsWith("Waiting", StringComparison.OrdinalIgnoreCase)
              || _lastLiveStatus.StartsWith("Paused", StringComparison.OrdinalIgnoreCase))
        {
            statusLine = _lastLiveStatus.Replace("Waiting · ", "Paused · ");
            HeroSubText.Text = $"Lock when away will resume after {FormatMinutes(S.IdleMinutes)} away.";
        }
        else if (_lastLiveStatus.StartsWith("Locks in", StringComparison.OrdinalIgnoreCase)
              || _lastLiveStatus.StartsWith("Starts in", StringComparison.OrdinalIgnoreCase))
        {
            statusLine = $"PC protected · {_lastLiveStatus.ToLowerInvariant()}";
            HeroSubText.Text = $"Type your password blind to unlock, or press {S.HelloHotkey} for Windows Hello.";
        }
        else
        {
            statusLine = $"PC protected · locks after {FormatMinutes(S.IdleMinutes)} away";
            HeroSubText.Text = $"Type your password blind to unlock, or press {S.HelloHotkey} for Windows Hello.";
        }

        HeroStatusText.Text = statusLine;
        FooterStateText.Text = statusLine;
    }

    private void RefreshOverviewAndFooter()
    {
        bool hasPw = S.HasPassword;

        // Status chips
        ChipPwValue.Text = hasPw ? "Set" : "Not set";
        ChipHelloValue.Text = !_helloChecked ? "Checking…" : (_helloAvailable ? "Ready" : "Unavailable");
        ChipAutoValue.Text = S.AutoLockEnabled ? $"On · {S.IdleMinutes}m" : "Off";
        ChipBatteryValue.Text = S.BatteryGuardEnabled ? $"{S.BatteryGuardPercent}%" : "Off";

        // Quick settings sync
        _syncingQuick = true;
        QuickAutoCheck.IsChecked = S.AutoLockEnabled;
        QuickClockCheck.IsChecked = S.ShowAmbientClock;
        QuickNotifCheck.IsChecked = S.HideNotificationsWhileLocked;
        QuickBatteryCheck.IsChecked = S.BatteryGuardEnabled;
        _syncingQuick = false;
        QuickAutoSub.Text = S.AutoLockEnabled ? $"After {FormatMinutes(S.IdleMinutes)} away" : "Off";
        QuickBatterySub.Text = S.BatteryGuardEnabled ? $"Lock Windows at {S.BatteryGuardPercent}%" : "Off";

        // Security section header subtitles
        SecPwHeaderSub.Text = hasPw ? Strings.PasswordProtectionOn : Strings.PasswordProtectionOff;
        SecShortcutsHeaderSub.Text = $"Show Wallpaper: {S.ShowcaseHotkey} · Unlock PC: {S.HelloHotkey}";
        SecAttemptsHeaderSub.Text = $"Lock Windows after {S.MaxAttempts} wrong attempts";

        // First-run checklist (auto-hide when dismissed or all 3 complete)
        bool s1 = hasPw;
        bool s2 = hasPw && S.UnlockTested;
        bool s3 = _startupEnabled;
        int done = (s1 ? 1 : 0) + (s2 ? 1 : 0) + (s3 ? 1 : 0);

        ChecklistCard.Visibility = (S.ChecklistDismissed || done == 3) ? Visibility.Collapsed : Visibility.Visible;
        ChecklistProgressText.Text = $"{done} of 3 completed";
        StyleChecklistRow(CheckStep1Icon, CheckStep1Text, s1);
        StyleChecklistRow(CheckStep2Icon, CheckStep2Text, s2);
        StyleChecklistRow(CheckStep3Icon, CheckStep3Text, s3);

        ShortcutRecorderControl.PopulateKeycaps(HeroShortcutHint, S.ShowcaseHotkey, this, compact: true);
        UpdateHeroAndFooterStatus();
    }

    private void StyleChecklistRow(ContentControl icon, TextBlock label, bool completed)
    {
        icon.Content = completed ? IconCheckCircle : IconInfo;
        icon.Foreground = completed ? BrushSuccess : BrushTextMuted;
        label.Foreground = completed ? BrushTextMuted : BrushTextPrimary;
        label.TextDecorations = completed ? TextDecorations.Strikethrough : null;
    }

    private void DismissChecklist_Click(object sender, RoutedEventArgs e)
    {
        S.ChecklistDismissed = true;
        Save();
    }

    private void Quick_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading || _syncingQuick) return;
        if (sender == QuickAutoCheck) AutoLockCheck.IsChecked = QuickAutoCheck.IsChecked == true;
        else if (sender == QuickClockCheck) AmbientClockCheck.IsChecked = QuickClockCheck.IsChecked == true;
        else if (sender == QuickNotifCheck) HideNotificationsCheck.IsChecked = QuickNotifCheck.IsChecked == true;
        else if (sender == QuickBatteryCheck) BatteryGuardCheck.IsChecked = QuickBatteryCheck.IsChecked == true;
    }

    // ---- PART 1: Password Logic (Live Validation, Change, Test, Remove + Undo) ---

    private string CurrentNewPw => RevealNewBtn.IsChecked == true ? NewPasswordVisible.Text : NewPassword.Password;
    private string CurrentConfirmPw => RevealConfirmBtn.IsChecked == true ? ConfirmPasswordVisible.Text : ConfirmPassword.Password;

    private void UpdatePasswordSectionMode()
    {
        bool showSetSummary = S.HasPassword && !_editingPassword;
        PasswordSetPanel.Visibility = showSetSummary ? Visibility.Visible : Visibility.Collapsed;
        PasswordFormPanel.Visibility = showSetSummary ? Visibility.Collapsed : Visibility.Visible;
        PasswordFormHeading.Text = S.HasPassword ? "Change password" : "Set password";
        CancelChangeBtn.Visibility = S.HasPassword ? Visibility.Visible : Visibility.Collapsed;
        SavePasswordBtn.Content = S.HasPassword ? "Save new password" : "Set password";
    }

    private void ShowChangePassword_Click(object sender, RoutedEventArgs e)
    {
        _editingPassword = true;
        ResetPasswordFormInputs();
        UpdatePasswordSectionMode();
        NewPassword.Focus();
    }

    private void CancelChangePassword_Click(object sender, RoutedEventArgs e)
    {
        _editingPassword = false;
        ResetPasswordFormInputs();
        UpdatePasswordSectionMode();
    }

    private void ResetPasswordFormInputs()
    {
        _rehideNewTimer.Stop();
        _rehideConfirmTimer.Stop();
        _sameCheckDebounce.Stop();
        _sameCheckGen++;
        _newTouched = false;
        _confirmTouched = false;
        _sameAsSaved = false;
        _checkingSaved = false;
        _lastNewFeedbackKey = "";
        _lastConfirmFeedbackKey = "";

        RevealNewBtn.IsChecked = false;
        RevealConfirmBtn.IsChecked = false;
        NewPassword.Clear();
        ConfirmPassword.Clear();
        NewPasswordVisible.Clear();
        ConfirmPasswordVisible.Clear();
        RevalidatePasswordForm(triggerSameCheck: false);
    }

    private void PasswordField_FocusChanged(object sender, KeyboardFocusChangedEventArgs e) => UpdateCapsLockIndicator();
    private void PasswordField_CapsCheck(object sender, KeyEventArgs e) => UpdateCapsLockIndicator();

    private void UpdateCapsLockIndicator()
    {
        bool caps = Keyboard.IsKeyToggled(Key.CapsLock) || Console.CapsLock;
        if (caps)
        {
            if (CapsWarningRow.Visibility != Visibility.Visible)
            {
                CapsWarningRow.Opacity = 0;
                CapsWarningRow.Visibility = Visibility.Visible;
                AnimateOpacity(CapsWarningRow, 1.0, 140);
            }
        }
        else if (CapsWarningRow.Visibility == Visibility.Visible)
        {
            CapsWarningRow.Visibility = Visibility.Collapsed;
            CapsWarningRow.BeginAnimation(OpacityProperty, null);
            CapsWarningRow.Opacity = 0;
        }
    }

    private void PasswordField_Changed(object sender, RoutedEventArgs e)
    {
        if (CurrentNewPw.Length > 0) _newTouched = true;
        UpdateCapsLockIndicator();
        RevalidatePasswordForm(triggerSameCheck: true);
    }

    private void ConfirmField_Changed(object sender, RoutedEventArgs e)
    {
        if (CurrentConfirmPw.Length > 0) _confirmTouched = true;
        UpdateCapsLockIndicator();
        RevalidatePasswordForm(triggerSameCheck: false);
    }

    private void RevalidatePasswordForm(bool triggerSameCheck)
    {
        string p1 = CurrentNewPw;
        string p2 = CurrentConfirmPw;

        NewPasswordPlaceholder.Visibility = p1.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ConfirmPasswordPlaceholder.Visibility = p2.Length == 0 ? Visibility.Visible : Visibility.Collapsed;

        if (triggerSameCheck)
        {
            _sameCheckDebounce.Stop();
            _sameCheckGen++;
            _sameAsSaved = false;
            if (S.HasPassword && p1.Length >= PasswordValidator.MinLength && p1.Length <= PasswordValidator.MaxLength)
            {
                _checkingSaved = true;
                _sameCheckDebounce.Start();
            }
            else
            {
                _checkingSaved = false;
            }
        }

        var r = PasswordValidator.Validate(p1, p2, _newTouched, _confirmTouched, _sameAsSaved, _checkingSaved);
        ApplyValidationResult(r);
    }

    private async Task RunSameAsSavedCheckAsync()
    {
        int gen = _sameCheckGen;
        string candidate = CurrentNewPw;
        if (!S.HasPassword || candidate.Length < PasswordValidator.MinLength)
        {
            _checkingSaved = false;
            RevalidatePasswordForm(triggerSameCheck: false);
            return;
        }

        bool matches = await Task.Run(() => S.VerifyPassword(candidate));
        if (gen != _sameCheckGen || !IsLoaded) return;

        _checkingSaved = false;
        _sameAsSaved = matches;
        RevalidatePasswordForm(triggerSameCheck: false);
    }

    private void ApplyValidationResult(PasswordValidationResult r)
    {
        // Field 1 inline message (150ms fade, no layout jump)
        UpdateFeedbackRow(NewFeedbackRow, NewFeedbackIcon, NewFeedbackText, r.NewState, r.NewMessage, ref _lastNewFeedbackKey);

        // Field 2 inline message
        UpdateFeedbackRow(ConfirmFeedbackRow, ConfirmFeedbackIcon, ConfirmFeedbackText, r.ConfirmState, r.ConfirmMessage, ref _lastConfirmFeedbackKey);

        // Edge spaces non-blocking warning
        EdgeSpaceWarningRow.Visibility = r.HasEdgeSpaces ? Visibility.Visible : Visibility.Collapsed;

        // Strength meter hint
        if (r.Strength == PasswordStrength.None)
        {
            StrengthRow.Visibility = Visibility.Collapsed;
        }
        else
        {
            StrengthRow.Visibility = Visibility.Visible;
            if (r.Strength == PasswordStrength.Weak)
            {
                StrengthBar1.Background = BrushError;
                StrengthBar2.Background = StrengthOffBrush;
                StrengthBar3.Background = StrengthOffBrush;
                StrengthLabel.Text = Strings.StrengthWeak;
                StrengthLabel.Foreground = BrushError;
            }
            else if (r.Strength == PasswordStrength.Okay)
            {
                StrengthBar1.Background = BrushWarning;
                StrengthBar2.Background = BrushWarning;
                StrengthBar3.Background = StrengthOffBrush;
                StrengthLabel.Text = Strings.StrengthOkay;
                StrengthLabel.Foreground = BrushWarning;
            }
            else
            {
                StrengthBar1.Background = BrushSuccess;
                StrengthBar2.Background = BrushSuccess;
                StrengthBar3.Background = BrushSuccess;
                StrengthLabel.Text = Strings.StrengthStrong;
                StrengthLabel.Foreground = BrushSuccess;
            }
        }

        // Save button state + disabled tooltip
        SavePasswordBtn.IsEnabled = r.CanSave;
        SavePasswordBtn.ToolTip = r.CanSave ? "Save your unlock password" : r.DisabledReason;
    }

    private void UpdateFeedbackRow(
        FrameworkElement row,
        ContentControl icon,
        TextBlock text,
        ValidationState state,
        string message,
        ref string lastKey)
    {
        string key = $"{state}|{message}";
        if (key == lastKey) return;
        lastKey = key;

        if (state == ValidationState.None || string.IsNullOrEmpty(message))
        {
            AnimateOpacity(row, 0.0);
            text.Text = "";
            return;
        }

        (Geometry geo, Brush brush) = state switch
        {
            ValidationState.Error => (IconXCircle, BrushError),
            ValidationState.Success => (IconCheckCircle, BrushSuccess),
            _ => (IconInfo, BrushTextSecondary),
        };

        icon.Content = geo;
        icon.Foreground = brush;
        text.Foreground = state == ValidationState.Hint ? BrushTextSecondary : brush;
        text.Text = message;
        AnimateOpacity(row, 1.0);
    }

    private static void AnimateOpacity(UIElement el, double to, int durationMs = 150)
    {
        if (SystemParameters.ClientAreaAnimation)
        {
            el.BeginAnimation(OpacityProperty, new DoubleAnimation(to, TimeSpan.FromMilliseconds(durationMs))
            {
                EasingFunction = EaseOutCubic,
            });
        }
        else
        {
            el.BeginAnimation(OpacityProperty, null);
            el.Opacity = to;
        }
    }

    private void RevealNew_Changed(object sender, RoutedEventArgs e)
    {
        bool show = RevealNewBtn.IsChecked == true;
        if (show)
        {
            NewPasswordVisible.Text = NewPassword.Password;
            NewPassword.Visibility = Visibility.Collapsed;
            NewPasswordVisible.Visibility = Visibility.Visible;
            NewPasswordVisible.Focus();
            NewPasswordVisible.CaretIndex = NewPasswordVisible.Text.Length;
            _rehideNewTimer.Stop();
            _rehideNewTimer.Start();
        }
        else
        {
            _rehideNewTimer.Stop();
            NewPassword.Password = NewPasswordVisible.Text;
            NewPasswordVisible.Visibility = Visibility.Collapsed;
            NewPassword.Visibility = Visibility.Visible;
            NewPassword.Focus();
        }
    }

    private void RevealConfirm_Changed(object sender, RoutedEventArgs e)
    {
        bool show = RevealConfirmBtn.IsChecked == true;
        if (show)
        {
            ConfirmPasswordVisible.Text = ConfirmPassword.Password;
            ConfirmPassword.Visibility = Visibility.Collapsed;
            ConfirmPasswordVisible.Visibility = Visibility.Visible;
            ConfirmPasswordVisible.Focus();
            ConfirmPasswordVisible.CaretIndex = ConfirmPasswordVisible.Text.Length;
            _rehideConfirmTimer.Stop();
            _rehideConfirmTimer.Start();
        }
        else
        {
            _rehideConfirmTimer.Stop();
            ConfirmPassword.Password = ConfirmPasswordVisible.Text;
            ConfirmPasswordVisible.Visibility = Visibility.Collapsed;
            ConfirmPassword.Visibility = Visibility.Visible;
            ConfirmPassword.Focus();
        }
    }

    private void Password_KeyDown(object sender, KeyEventArgs e)
    {
        UpdateCapsLockIndicator();
        if (e.Key != Key.Enter) return;
        if (sender == NewPassword || sender == NewPasswordVisible)
        {
            if (RevealConfirmBtn.IsChecked == true) ConfirmPasswordVisible.Focus();
            else ConfirmPassword.Focus();
        }
        else if (SavePasswordBtn.IsEnabled)
        {
            SavePassword_Click(sender, e);
        }
    }

    private async void SavePassword_Click(object sender, RoutedEventArgs e)
    {
        if (_savingPassword) return;
        string p1 = CurrentNewPw;
        string p2 = CurrentConfirmPw;

        _savingPassword = true;
        SavePasswordBtn.IsEnabled = false;
        SavePasswordBtn.Content = "Saving…";
        try
        {
            // Final safeguard if user hit Save before debounce finished
            if (S.HasPassword)
            {
                bool same = await Task.Run(() => S.VerifyPassword(p1));
                if (!IsLoaded) return;
                if (same)
                {
                    _sameAsSaved = true;
                    _checkingSaved = false;
                    RevalidatePasswordForm(triggerSameCheck: false);
                    return;
                }
            }

            var check = PasswordValidator.Validate(p1, p2, newTouched: true, confirmTouched: true);
            if (!check.CanSave)
            {
                ApplyValidationResult(check);
                return;
            }

            await Task.Run(() => S.SetPassword(p1));
            if (!IsLoaded) return;
            S.UnlockTested = false; // new password hasn't been tested yet
            _undoPasswordSnapshot = null;
            Save();

            _editingPassword = false;
            ResetPasswordFormInputs();
            UpdatePasswordSectionMode();
            ShowToast(Strings.ToastPasswordSaved, IconCheckCircle, BrushSuccess);
        }
        finally
        {
            _savingPassword = false;
            if (IsLoaded && _editingPassword)
            {
                UpdatePasswordSectionMode();
                RevalidatePasswordForm(triggerSameCheck: false);
            }
        }
    }

    private void TestUnlock_Click(object sender, RoutedEventArgs e)
    {
        if (!S.HasPassword)
        {
            GoSecurityPassword_Click(sender, e);
            return;
        }
        var dlg = new TestUnlockDialog(S) { Owner = this };
        dlg.ShowDialog();
        if (dlg.Verified && !S.UnlockTested)
        {
            S.UnlockTested = true;
            Save();
            ShowToast("Unlock password verified", IconCheckCircle, BrushSuccess);
        }
    }

    private void RemovePassword_Click(object sender, RoutedEventArgs e)
    {
        if (!S.HasPassword) return;
        var dlg = new RemovePasswordDialog(S, _helloAvailable) { Owner = this };
        if (dlg.ShowDialog() != true || !dlg.Confirmed) return;

        // Keep salted hash snapshot in RAM for 8 seconds to support instant Undo without storing plaintext.
        _undoPasswordSnapshot = S.CapturePasswordSnapshot();
        S.ClearPassword();
        S.UnlockTested = false;
        Save();

        _editingPassword = true;
        ResetPasswordFormInputs();
        UpdatePasswordSectionMode();
        ShowToast(Strings.ToastPasswordRemoved, IconInfo, BrushWarning, allowUndo: true, durationSeconds: 8);
    }

    private void ToastUndo_Click(object sender, RoutedEventArgs e)
    {
        if (_undoPasswordSnapshot == null) return;
        S.RestorePasswordSnapshot(_undoPasswordSnapshot);
        _undoPasswordSnapshot = null;
        Save();

        _editingPassword = false;
        ResetPasswordFormInputs();
        UpdatePasswordSectionMode();
        ShowToast(Strings.ToastPasswordRestored, IconCheckCircle, BrushSuccess);
    }

    // ---- Toast Helper ------------------------------------------------------

    private void ShowToast(string message, Geometry icon, Brush brush, bool allowUndo = false, double durationSeconds = 3.5)
    {
        _toastTimer.Stop();
        _toastGen++;
        ToastIcon.Content = icon;
        ToastIcon.Foreground = brush;
        ToastText.Text = message;
        ToastUndoBtn.Visibility = allowUndo ? Visibility.Visible : Visibility.Collapsed;
        ToastBar.Visibility = Visibility.Visible;

        if (SystemParameters.ClientAreaAnimation)
        {
            var tt = ToastBar.RenderTransform as TranslateTransform;
            if (tt == null) { tt = new TranslateTransform(); ToastBar.RenderTransform = tt; }
            ToastBar.BeginAnimation(OpacityProperty, new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = EaseOutCubic });
            tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(10.0, 0.0, TimeSpan.FromMilliseconds(180)) { EasingFunction = EaseOutCubic });
        }
        else
        {
            ToastBar.Opacity = 1.0;
        }

        _toastTimer.Interval = TimeSpan.FromSeconds(durationSeconds);
        _toastTimer.Start();
    }

    private void HideToast()
    {
        _toastTimer.Stop();
        int gen = ++_toastGen;
        _undoPasswordSnapshot = null;

        if (!SystemParameters.ClientAreaAnimation || ToastBar.Visibility != Visibility.Visible)
        {
            ToastUndoBtn.Visibility = Visibility.Collapsed;
            ToastBar.Visibility = Visibility.Collapsed;
            ToastBar.Opacity = 0;
            return;
        }

        var tt = ToastBar.RenderTransform as TranslateTransform;
        if (tt == null) { tt = new TranslateTransform(); ToastBar.RenderTransform = tt; }
        var fadeOut = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = EaseOutCubic };
        fadeOut.Completed += (_, _) =>
        {
            if (_toastGen != gen) return;
            ToastUndoBtn.Visibility = Visibility.Collapsed;
            ToastBar.Visibility = Visibility.Collapsed;
        };
        ToastBar.BeginAnimation(OpacityProperty, fadeOut);
        tt.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(8.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = EaseOutCubic });
    }

    // ---- Options, Sliders, Segmented Controls & Presets --------------------

    private static int IdleMinutesToIndex(int minutes)
    {
        int best = 0;
        int bestDiff = int.MaxValue;
        for (int i = 0; i < IdleSteps.Length; i++)
        {
            int d = Math.Abs(IdleSteps[i] - minutes);
            if (d < bestDiff) { bestDiff = d; best = i; }
        }
        return best;
    }

    private static string FormatMinutes(int m) => m == 1 ? "1 minute" : $"{m} minutes";

    private static string FormatCornerLabel(string corner) => corner switch
    {
        "TopLeft" => "Top left",
        "TopRight" => "Top right",
        "BottomRight" => "Bottom right",
        _ => "Bottom left",
    };

    private static void FillStrings(ComboBox combo, (string Value, string Label)[] choices, string current)
    {
        combo.Items.Clear();
        foreach (var (val, label) in choices)
        {
            var item = new ComboBoxItem { Content = label, Tag = val };
            combo.Items.Add(item);
            if (string.Equals(val, current, StringComparison.OrdinalIgnoreCase)) combo.SelectedItem = item;
        }
        if (combo.SelectedItem == null && combo.Items.Count > 0) combo.SelectedIndex = 0;
    }

    private void SelectAttemptsRadio(int maxAttempts)
    {
        Attempts3.IsChecked = maxAttempts <= 3;
        Attempts10.IsChecked = maxAttempts >= 10;
        if (Attempts3.IsChecked != true && Attempts10.IsChecked != true) Attempts5.IsChecked = true;
    }

    private void SelectBatteryRadio(int pct)
    {
        Batt10.IsChecked = pct <= 10;
        Batt15.IsChecked = pct is > 10 and <= 15;
        Batt25.IsChecked = pct is > 20 and <= 25;
        Batt30.IsChecked = pct > 25;
        if (Batt10.IsChecked != true && Batt15.IsChecked != true && Batt25.IsChecked != true && Batt30.IsChecked != true)
            Batt20.IsChecked = true;
    }

    private void SelectClockSizeRadio(string size)
    {
        SizeSmall.IsChecked = string.Equals(size, "Small", StringComparison.OrdinalIgnoreCase);
        SizeLarge.IsChecked = string.Equals(size, "Large", StringComparison.OrdinalIgnoreCase);
        if (SizeSmall.IsChecked != true && SizeLarge.IsChecked != true) SizeMedium.IsChecked = true;
    }

    private void SelectCornerHotspot(string corner)
    {
        CornerTL.IsChecked = string.Equals(corner, "TopLeft", StringComparison.OrdinalIgnoreCase);
        CornerTR.IsChecked = string.Equals(corner, "TopRight", StringComparison.OrdinalIgnoreCase);
        CornerBR.IsChecked = string.Equals(corner, "BottomRight", StringComparison.OrdinalIgnoreCase);
        if (CornerTL.IsChecked != true && CornerTR.IsChecked != true && CornerBR.IsChecked != true)
            CornerBL.IsChecked = true;
        CornerSelectedLabel.Text = $"Click a corner on the monitor · {FormatCornerLabel(S.ClockCorner)}";
    }

    private void UpdateEnabledState(bool animate = true)
    {
        void SetDim(UIElement el, double op)
        {
            if (animate) AnimateOpacity(el, op, 140);
            else { el.BeginAnimation(OpacityProperty, null); el.Opacity = op; }
        }

        bool auto = AutoLockCheck.IsChecked == true;
        IdleSlider.IsEnabled = auto;
        SetDim(IdleTimeoutRow, auto ? 1.0 : 0.5);
        CountdownCheck.IsEnabled = auto;
        SetDim(CountdownRow, auto ? 1.0 : 0.5);
        FullscreenCheck.IsEnabled = auto;
        VideoBusyCheck.IsEnabled = auto;
        AudioCheck.IsEnabled = auto;
        SetDim(PauseConditionsGroup, auto ? 1.0 : 0.52);

        bool batt = BatteryGuardCheck.IsChecked == true;
        Batt10.IsEnabled = Batt15.IsEnabled = Batt20.IsEnabled = Batt25.IsEnabled = Batt30.IsEnabled = batt;
        SetDim(BatteryThresholdRow, batt ? 1.0 : 0.5);

        bool clock = AmbientClockCheck.IsChecked == true;
        CornerTL.IsEnabled = CornerTR.IsEnabled = CornerBL.IsEnabled = CornerBR.IsEnabled = clock;
        SizeSmall.IsEnabled = SizeMedium.IsEnabled = SizeLarge.IsEnabled = clock;
        ClockOpacitySlider.IsEnabled = clock;
        ClockFontCombo.IsEnabled = clock;
        Clock24HourCheck.IsEnabled = clock;
        ClockSecondsCheck.IsEnabled = clock;

        double co = clock ? 1.0 : 0.5;
        SetDim(ClockCornerRow, co);
        SetDim(ClockSizeRow, co);
        SetDim(ClockOpacityRow, co);
        SetDim(ClockFontRow, co);
        SetDim(Clock24HourRow, co);
        SetDim(ClockSecondsRow, co);
    }

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        S.CloseToTrayOnClose = CloseToTrayCheck.IsChecked == true;
        S.AutoLockEnabled = AutoLockCheck.IsChecked == true;
        S.SkipWhenFullscreen = FullscreenCheck.IsChecked == true;
        S.SkipWhenVideoOrBusy = VideoBusyCheck.IsChecked == true;
        S.SkipWhenAudioPlaying = AudioCheck.IsChecked == true;
        S.ShowPreLockCountdown = CountdownCheck.IsChecked == true;
        S.HideNotificationsWhileLocked = HideNotificationsCheck.IsChecked == true;
        S.BatteryGuardEnabled = BatteryGuardCheck.IsChecked == true;
        S.KeepAwakeOnlyWhenPluggedIn = PluggedInOnlyCheck.IsChecked == true;
        S.ShowAmbientClock = AmbientClockCheck.IsChecked == true;
        S.ClockUse24Hour = Clock24HourCheck.IsChecked == true;
        S.ClockShowSeconds = ClockSecondsCheck.IsChecked == true;

        if (ClockFontCombo.SelectedItem is ComboBoxItem { Tag: string font }) S.ClockFont = font;
        if (FadeSpeedCombo.SelectedItem is ComboBoxItem { Tag: string fade }) S.FadeSpeed = fade;

        UpdateEnabledState(animate: true);
        UpdateClockPreviews();
        Save();
    }

    private void IdleSlider_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        int idx = Math.Clamp((int)Math.Round(e.NewValue), 0, IdleSteps.Length - 1);
        int mins = IdleSteps[idx];
        IdleValueLabel.Text = FormatMinutes(mins);
        if (_loading || S.IdleMinutes == mins) return;
        S.IdleMinutes = mins;
        RefreshOverviewAndFooter();
        ScheduleDeferredSave(refreshPower: true);
    }

    private void ClockOpacity_ValueChanged(object sender, RoutedPropertyChangedEventArgs<double> e)
    {
        if (!IsLoaded) return;
        int pct = Math.Clamp((int)Math.Round(e.NewValue), 30, 100);
        ClockOpacityLabel.Text = $"{pct}%";
        if (_loading || S.ClockOpacity == pct) return;
        S.ClockOpacity = pct;
        UpdateClockPreviews();
        ScheduleDeferredSave(refreshPower: false);
    }

    private void ScheduleDeferredSave(bool refreshPower)
    {
        _pendingDeferredSave = true;
        if (refreshPower) _pendingPowerRefresh = true;
        _deferredSaveTimer.Stop();
        _deferredSaveTimer.Start();
    }

    private void FlushDeferredSave()
    {
        _deferredSaveTimer.Stop();
        if (!_pendingDeferredSave) return;
        bool doPower = _pendingPowerRefresh;
        _pendingDeferredSave = false;
        _pendingPowerRefresh = false;
        Save();
        if (doPower) _ = RefreshPowerAsync();
    }

    private void Attempts_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (sender is RadioButton { Tag: string s } && int.TryParse(s, out int v)) { S.MaxAttempts = v; Save(); }
    }

    private void BatteryPct_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (sender is RadioButton { Tag: string s } && int.TryParse(s, out int v)) { S.BatteryGuardPercent = v; Save(); }
    }

    private void ClockSize_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (sender is RadioButton { Tag: string sz }) { S.ClockSize = sz; UpdateClockPreviews(); Save(); }
    }

    private void CornerHotspot_Checked(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        if (sender is RadioButton { Tag: string corner })
        {
            S.ClockCorner = corner;
            CornerSelectedLabel.Text = $"Click a corner on the monitor · {FormatCornerLabel(corner)}";
            UpdateClockPreviews();
            Save();
        }
    }

    // One-Click Pause Rule Presets (Part 4)
    private void ApplyPreset(string name, int idleMins, bool video, bool audio, bool fullscreen, bool countdown, bool hideNotifs)
    {
        _loading = true;
        S.AutoLockEnabled = true;
        S.IdleMinutes = idleMins;
        S.SkipWhenVideoOrBusy = video;
        S.SkipWhenAudioPlaying = audio;
        S.SkipWhenFullscreen = fullscreen;
        S.ShowPreLockCountdown = countdown;
        S.HideNotificationsWhileLocked = hideNotifs;

        AutoLockCheck.IsChecked = true;
        IdleSlider.Value = IdleMinutesToIndex(idleMins);
        IdleValueLabel.Text = FormatMinutes(idleMins);
        VideoBusyCheck.IsChecked = video;
        AudioCheck.IsChecked = audio;
        FullscreenCheck.IsChecked = fullscreen;
        CountdownCheck.IsChecked = countdown;
        HideNotificationsCheck.IsChecked = hideNotifs;
        _loading = false;

        UpdateEnabledState(animate: true);
        Save();
        _ = RefreshPowerAsync();
        ShowToast($"{name} preset applied", IconCheckCircle, BrushSuccess);
    }

    private void PresetWork_Click(object sender, RoutedEventArgs e)
        => ApplyPreset("Work", idleMins: 5, video: true, audio: true, fullscreen: true, countdown: true, hideNotifs: true);

    private void PresetGaming_Click(object sender, RoutedEventArgs e)
        => ApplyPreset("Gaming", idleMins: 10, video: true, audio: true, fullscreen: true, countdown: true, hideNotifs: true);

    private void PresetPresentation_Click(object sender, RoutedEventArgs e)
        => ApplyPreset("Presentation", idleMins: 15, video: true, audio: false, fullscreen: true, countdown: false, hideNotifs: true);

    // ---- Live Clock Preview (synced on both Overview & Appearance) ---------

    private void UpdateClockPreviews()
    {
        if (PreviewClockPanel == null || OvClockPanel == null) return;

        var now = DateTime.Now;
        string fmt = S.ClockUse24Hour
            ? (S.ClockShowSeconds ? "HH:mm:ss" : "HH:mm")
            : (S.ClockShowSeconds ? "h:mm:ss" : "h:mm");
        string timeText = now.ToString(fmt);
        string ampm = S.ClockUse24Hour ? "" : now.ToString("tt");
        string dateText = now.ToString("dddd, MMM d");

        string renderKey = $"{timeText}|{ampm}|{dateText}|{S.ShowAmbientClock}|{S.ClockCorner}|{S.ClockSize}|{S.ClockOpacity}|{S.ClockFont}";
        if (renderKey == _lastClockRenderKey) return;
        _lastClockRenderKey = renderKey;

        double sizeScale = S.ClockSize switch { "Small" => 0.78, "Large" => 1.2, _ => 1.0 };
        if (_cachedClockFontFamily == null || _cachedClockFontName != S.ClockFont)
        {
            _cachedClockFontName = S.ClockFont;
            _cachedClockFontFamily = new FontFamily($"{S.ClockFont}, Segoe UI");
        }
        var fontFamily = _cachedClockFontFamily;
        double opacity = S.ShowAmbientClock ? Math.Clamp(S.ClockOpacity / 100.0, 0.3, 1.0) : 0.16;

        bool right = S.ClockCorner is "TopRight" or "BottomRight";
        bool top = S.ClockCorner is "TopLeft" or "TopRight";
        var hAlign = right ? HorizontalAlignment.Right : HorizontalAlignment.Left;
        var vAlign = top ? VerticalAlignment.Top : VerticalAlignment.Bottom;

        ApplyClockToPanel(PreviewClockPanel, PreviewTimeRow, PreviewDateRow,
            PreviewTimeText, PreviewTimeShadow, PreviewAmPmWrap, PreviewAmPmText, PreviewAmPmShadow,
            PreviewDateText, PreviewDateShadow,
            timeText, ampm, dateText, fontFamily, 34 * sizeScale, 11.5 * sizeScale, hAlign, vAlign, opacity);
        PreviewHiddenPill.Visibility = S.ShowAmbientClock ? Visibility.Collapsed : Visibility.Visible;

        ApplyClockToPanel(OvClockPanel, OvTimeRow, OvDateRow,
            OvTimeText, OvTimeShadow, OvAmPmWrap, OvAmPmText, OvAmPmShadow,
            OvDateText, OvDateShadow,
            timeText, ampm, dateText, fontFamily, 29 * sizeScale, 10.5 * sizeScale, hAlign, vAlign,
            S.ShowAmbientClock ? Math.Clamp(S.ClockOpacity / 100.0, 0.3, 1.0) : 0.0);
        OvClockOffBadge.Visibility = S.ShowAmbientClock ? Visibility.Collapsed : Visibility.Visible;
    }

    private static void ApplyClockToPanel(
        StackPanel panel, StackPanel timeRow, Grid dateRow,
        TextBlock time, TextBlock timeShadow, Grid ampmWrap, TextBlock ampm, TextBlock ampmShadow,
        TextBlock date, TextBlock dateShadow,
        string timeText, string ampmText, string dateText, FontFamily font, double timeSize, double subSize,
        HorizontalAlignment hAlign, VerticalAlignment vAlign, double opacity)
    {
        panel.HorizontalAlignment = hAlign;
        panel.VerticalAlignment = vAlign;
        panel.Opacity = opacity;
        timeRow.HorizontalAlignment = hAlign;
        dateRow.HorizontalAlignment = hAlign;

        time.FontFamily = timeShadow.FontFamily = font;
        time.FontSize = timeShadow.FontSize = timeSize;
        time.Text = timeShadow.Text = timeText;

        ampm.FontSize = ampmShadow.FontSize = subSize;
        ampm.Text = ampmShadow.Text = ampmText;
        ampmWrap.Visibility = string.IsNullOrEmpty(ampmText) ? Visibility.Collapsed : Visibility.Visible;

        date.FontSize = dateShadow.FontSize = subSize;
        date.Text = dateShadow.Text = dateText;
    }

    // ---- Reusable Shortcut Recorder Coordination ---------------------------

    private void InitializeShortcutRecorders()
    {
        ShowcaseShortcutRow.OtherActionName = Strings.ShortcutRowHelloUnlock;
        ShowcaseShortcutRow.OtherHotkeyProvider = () => S.HelloHotkey;
        ShowcaseShortcutRow.CommitGuard = ProbeGlobalShortcut;
        ShowcaseShortcutRow.RecordingStarting += OnRecorderStarting;
        ShowcaseShortcutRow.RecordingEnded += OnRecorderEnded;
        ShowcaseShortcutRow.ShortcutCommitted += hk =>
        {
            S.ShowcaseHotkey = hk;
            Save();
        };
        ShowcaseShortcutRow.ShortcutReset += hk =>
        {
            S.ShowcaseHotkey = hk;
            Save();
            ShowToast(Strings.ShortcutResetToast, IconCheckCircle, BrushSuccess);
        };
        ShowcaseShortcutRow.Bind(S.ShowcaseHotkey, AppSettings.DefaultShowcaseHotkey);

        HelloShortcutRow.OtherActionName = Strings.ShortcutRowStartShowcase;
        HelloShortcutRow.OtherHotkeyProvider = () => S.ShowcaseHotkey;
        HelloShortcutRow.CommitGuard = null; // Runs strictly inside our lock hook while locked
        HelloShortcutRow.RecordingStarting += OnRecorderStarting;
        HelloShortcutRow.RecordingEnded += OnRecorderEnded;
        HelloShortcutRow.ShortcutCommitted += hk =>
        {
            S.HelloHotkey = hk;
            Save();
        };
        HelloShortcutRow.ShortcutReset += hk =>
        {
            S.HelloHotkey = hk;
            Save();
            ShowToast(Strings.ShortcutResetToast, IconCheckCircle, BrushSuccess);
        };
        HelloShortcutRow.Bind(S.HelloHotkey, AppSettings.DefaultHelloHotkey);
    }

    private string? ProbeGlobalShortcut(Hotkey candidate)
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd == IntPtr.Zero) return null;
        const int probeId = 0x5754;
        if (!Native.RegisterHotKey(hwnd, probeId, candidate.NativeModifiers, (uint)candidate.Key))
            return Strings.ShortcutInUseExternal;
        Native.UnregisterHotKey(hwnd, probeId);
        return null;
    }

    private void OnRecorderStarting(ShortcutRecorderControl recorder)
    {
        if (_activeRecorder != null && _activeRecorder != recorder)
        {
            _switchingRecorder = true;
            try { _activeRecorder.CancelRecording(restoreFocus: false); }
            finally { _switchingRecorder = false; }
        }

        _activeRecorder = recorder;
        if (!_hotkeysSuspended)
        {
            _hotkeysSuspended = true;
            AppIpc.SuspendDaemonHotkeysAndWait();
        }
    }

    private void OnRecorderEnded(ShortcutRecorderControl recorder)
    {
        if (_activeRecorder == recorder)
        {
            _activeRecorder = null;
            _suppressSysMenuUntilTick = Environment.TickCount64 + 350;
        }
        if (_activeRecorder == null && !_switchingRecorder)
            EnsureHotkeysResumed();
    }

    private IntPtr WndProcHook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        const int WM_SYSCHAR = 0x0106;
        const int WM_SYSCOMMAND = 0x0112;
        const int SC_KEYMENU = 0xF100;

        if (_activeRecorder != null || Environment.TickCount64 < _suppressSysMenuUntilTick)
        {
            if (msg == WM_SYSCHAR)
            {
                handled = true;
                return IntPtr.Zero;
            }
            if (msg == WM_SYSCOMMAND && ((wParam.ToInt64() & 0xFFF0) == SC_KEYMENU))
            {
                handled = true;
                return IntPtr.Zero;
            }
        }
        return IntPtr.Zero;
    }

    private void EnsureHotkeysResumed()
    {
        if (!_hotkeysSuspended) return;
        _hotkeysSuspended = false;
        AppIpc.Signal(AppIpc.ResumeHotkeysEvent);
    }

    private void CancelCapture()
    {
        if (_activeRecorder != null)
            _activeRecorder.CancelRecording(restoreFocus: false);
        else
            EnsureHotkeysResumed();
    }

    private void Window_PreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (_activeRecorder == null || _activeRecorder.ContainsMouse) return;
        _activeRecorder.CancelRecording(restoreFocus: false);
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Capital)
            Dispatcher.BeginInvoke(DispatcherPriority.Input, new Action(UpdateCapsLockIndicator));

        if (_activeRecorder != null)
        {
            _activeRecorder.HandlePreviewKeyDown(e);
            return;
        }

        if (e.Key is Key.PageUp or Key.PageDown or Key.Home or Key.End or Key.Up or Key.Down)
            StopSmoothScroll();

        // Fast keyboard tab switching (Ctrl+1..6) when not editing text or recording a shortcut.
        if (Keyboard.Modifiers == ModifierKeys.Control)
        {
            RadioButton? target = e.Key switch
            {
                Key.D1 => NavOverview,
                Key.D2 => NavGeneral,
                Key.D3 => NavSecurity,
                Key.D4 => NavAutomation,
                Key.D5 => NavAppearance,
                Key.D6 => NavDiagnostics,
                _ => null,
            };
            if (target != null)
            {
                e.Handled = true;
                NavigateTo(target);
            }
        }
    }

    private void Window_PreviewKeyUp(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Capital || _activePage == "security")
            UpdateCapsLockIndicator();
        _activeRecorder?.HandlePreviewKeyUp(e);
    }

    // ---- Windows Hello Test ------------------------------------------------

    private async void TestHello_Click(object sender, RoutedEventArgs e)
    {
        CancelCapture();
        TestHelloButton.IsEnabled = false;
        HelloTestStatusRow.Visibility = Visibility.Visible;
        HelloTestStatusIcon.Content = IconInfo;
        HelloTestStatusIcon.Foreground = BrushAccent;
        HelloTestStatusText.Text = "Waiting for Windows Hello verification…";
        HelloTestStatusText.Foreground = BrushTextSecondary;

        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            bool ok = await WindowsHello.TestForHandleAsync(hwnd, "Test fingerprint / PIN unlock for Wallpaper Showcase", TimeSpan.FromSeconds(30));
            if (!IsLoaded) return;
            if (ok)
            {
                _helloAvailable = true;
                _helloChecked = true;
                HelloAvailIcon.Content = IconCheckCircle;
                HelloAvailIcon.Foreground = BrushSuccess;
                HelloAvailText.Text = "Windows Hello is ready (fingerprint / PIN).";
                HelloAvailText.Foreground = BrushTextSecondary;
                SecHelloHeaderSub.Text = "Ready (fingerprint / PIN)";
                HelloTestStatusIcon.Content = IconCheckCircle;
                HelloTestStatusIcon.Foreground = BrushSuccess;
                HelloTestStatusText.Text = "Authentication test succeeded. Fingerprint / PIN unlock is working.";
                HelloTestStatusText.Foreground = BrushSuccess;
            }
            else
            {
                var (avail, desc) = await WindowsHello.GetAvailabilityAsync();
                _helloAvailable = avail;
                _helloChecked = true;
                HelloAvailIcon.Content = avail ? IconCheckCircle : IconAlertTriangle;
                HelloAvailIcon.Foreground = avail ? BrushSuccess : BrushWarning;
                HelloAvailText.Text = desc;
                HelloAvailText.Foreground = avail ? BrushTextSecondary : BrushWarning;
                SecHelloHeaderSub.Text = avail ? "Ready (fingerprint / PIN)" : "Unavailable";
                HelloTestStatusIcon.Content = avail ? IconXCircle : IconAlertTriangle;
                HelloTestStatusIcon.Foreground = avail ? BrushError : BrushWarning;
                HelloTestStatusText.Text = avail ? "Authentication test was canceled or did not verify." : "Authentication unavailable — " + desc;
                HelloTestStatusText.Foreground = avail ? BrushError : BrushWarning;
            }
            RefreshOverviewAndFooter();
        }
        finally
        {
            if (IsLoaded)
            {
                TestHelloButton.IsEnabled = true;
                Activate();
            }
        }
    }

    // ---- Startup, Diagnostics, Updates, Save -------------------------------

    private async void Startup_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool enable = StartupCheck.IsChecked == true;
        StartupCheck.IsEnabled = false;
        try
        {
            await Task.Run(() => { if (enable) StartupManager.Enable(); else StartupManager.Disable(); });
            if (!IsLoaded) return;
            _startupEnabled = enable;
            StartupStatusRow.Visibility = Visibility.Visible;
            StartupStatusIcon.Content = enable ? IconCheckCircle : IconInfo;
            StartupStatusIcon.Foreground = enable ? BrushSuccess : BrushTextMuted;
            StartupStatusText.Text = enable ? "Will start quietly in the tray when you sign in." : "Automatic startup is turned off.";
            StartupStatusText.Foreground = BrushTextSecondary;
            RefreshOverviewAndFooter();
        }
        catch (Exception ex)
        {
            StartupStatusRow.Visibility = Visibility.Visible;
            StartupStatusIcon.Content = IconXCircle;
            StartupStatusIcon.Foreground = BrushError;
            StartupStatusText.Text = "Couldn't update startup: " + ex.Message;
            StartupStatusText.Foreground = BrushError;
            _loading = true;
            StartupCheck.IsChecked = !enable;
            _loading = false;
        }
        finally
        {
            if (IsLoaded) StartupCheck.IsEnabled = true;
        }
    }

    private async Task RefreshPowerAsync()
    {
        int gen = ++_powerCheckGen;
        int idleMins = S.IdleMinutes;
        var (schemeChecked, warnings) = await Task.Run(() => PowerCheck.RunDiagnostic(idleMins));
        if (!IsLoaded || gen != _powerCheckGen) return;

        PowerList.ItemsSource = warnings;

        if (!schemeChecked && warnings.Count == 0)
        {
            PowerOkRow.Visibility = Visibility.Collapsed;
            PowerUnavailableRow.Visibility = Visibility.Visible;
            PowerList.Visibility = Visibility.Collapsed;
            DiagStatusIcon.Content = IconInfo;
            DiagStatusIcon.Foreground = BrushTextMuted;
            DiagSummaryText.Text = "Check unavailable — unable to query Windows power plan.";
        }
        else if (warnings.Count > 0)
        {
            PowerOkRow.Visibility = Visibility.Collapsed;
            PowerUnavailableRow.Visibility = Visibility.Collapsed;
            PowerList.Visibility = Visibility.Visible;
            DiagStatusIcon.Content = IconAlertTriangle;
            DiagStatusIcon.Foreground = BrushWarning;
            DiagSummaryText.Text = $"{warnings.Count} {(warnings.Count == 1 ? "warning" : "warnings")} found that may interrupt the showcase.";
            SetSectionExpanded("diag", true);
        }
        else
        {
            PowerOkRow.Visibility = Visibility.Visible;
            PowerUnavailableRow.Visibility = Visibility.Collapsed;
            PowerList.Visibility = Visibility.Collapsed;
            DiagStatusIcon.Content = IconCheckCircle;
            DiagStatusIcon.Foreground = BrushSuccess;
            DiagSummaryText.Text = "Checks passed — Windows power settings will not interrupt the showcase.";
        }
    }

    private async Task CheckUpdatesAsync(bool silent)
    {
        if (!silent)
        {
            CheckUpdatesBtn.IsEnabled = false;
            CheckUpdatesText.Text = "Checking…";
        }
        try
        {
            var info = await UpdateChecker.CheckAsync();
            if (!IsLoaded) return;
            if (info != null)
            {
                _availableUpdate = info;
                UpdateBannerText.Text = $"Wallpaper Showcase {info.Tag} is available (current: {UpdateChecker.CurrentVersionDisplay})";
                UpdateBanner.Visibility = Visibility.Visible;
                CheckUpdatesText.Text = $"Update to {info.Tag}";
                GeneralUpdateSub.Text = $"Version {info.Tag} is ready to install.";
            }
            else if (!silent)
            {
                CheckUpdatesText.Text = "Up to date";
                GeneralUpdateSub.Text = $"You're on the latest version ({UpdateChecker.CurrentVersionDisplay}).";
                await Task.Delay(2400);
                if (IsLoaded) CheckUpdatesText.Text = "Check for updates";
            }
        }
        finally
        {
            if (IsLoaded) CheckUpdatesBtn.IsEnabled = true;
        }
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate != null) { UpdateNow_Click(sender, e); return; }
        await CheckUpdatesAsync(silent: false);
    }

    private async void UpdateNow_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate == null) return;
        UpdateNowButton.IsEnabled = false;
        CheckUpdatesBtn.IsEnabled = false;
        UpdateBannerText.Text = $"Downloading Wallpaper Showcase {_availableUpdate.Tag}…";
        try
        {
            bool started = await UpdateChecker.DownloadAndInstallAsync(_availableUpdate,
                pct => Dispatcher.BeginInvoke(() => UpdateBannerText.Text = $"Downloading {_availableUpdate.Tag}… {pct}%"));
            if (started)
            {
                UpdateBannerText.Text = "Installing update…";
                _explicitCloseToTray = true;
                Close();
            }
            else
            {
                UpdateBannerText.Text = "Opened GitHub release page to download manually.";
                UpdateNowButton.IsEnabled = true;
                CheckUpdatesBtn.IsEnabled = true;
            }
        }
        catch
        {
            UpdateBannerText.Text = "Download failed — click Update now to retry.";
            UpdateNowButton.IsEnabled = true;
            CheckUpdatesBtn.IsEnabled = true;
        }
    }

    private void Save()
    {
        try
        {
            S.Save();
            AppIpc.Signal(AppIpc.ReloadSettingsEvent);
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, "Couldn't save settings: " + ex.Message, "Wallpaper Showcase",
                MessageBoxButton.OK, MessageBoxImage.Warning);
        }
        RefreshOverviewAndFooter();
    }

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        if (!S.HasPassword) return;
        AppIpc.Signal(AppIpc.StartNowEvent);
        _explicitCloseToTray = true;
        Close();
    }

    private void OpenPower_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:powersleep") { UseShellExecute = true }); }
        catch { }
    }

    private void Recheck_Click(object sender, RoutedEventArgs e) => _ = RefreshPowerAsync();

    private void CloseToTray_Click(object sender, RoutedEventArgs e)
    {
        _explicitCloseToTray = true;
        Close();
    }
}
