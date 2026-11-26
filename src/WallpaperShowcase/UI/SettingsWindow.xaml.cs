using System;
using System.Diagnostics;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using Microsoft.Win32;
using WallpaperShowcase.Core;
using WallpaperShowcase.Interop;

namespace WallpaperShowcase.UI;

public partial class SettingsWindow : Window
{
    private static readonly int[] IdleChoices = { 1, 2, 3, 5, 10, 15, 20, 30, 45, 60 };
    private static readonly int[] AttemptChoices = { 3, 5, 10 };
    private static readonly int[] BatteryChoices = { 10, 15, 20, 25, 30 };
    private static readonly (string Value, string Label)[] FadeChoices =
    {
        ("Instant", "Instant"),
        ("Smooth", "Smooth"),
        ("Cinematic", "Cinematic"),
    };
    private static readonly (string Value, string Label)[] CornerChoices =
    {
        ("BottomLeft", "Bottom left"),
        ("BottomRight", "Bottom right"),
        ("TopLeft", "Top left"),
        ("TopRight", "Top right"),
    };

    private static readonly Brush Good = new SolidColorBrush(Color.FromRgb(0x2E, 0xA0, 0x43));
    private static readonly Brush Warn = new SolidColorBrush(Color.FromRgb(0xE0, 0x8A, 0x00));
    private static readonly Brush Bad = new SolidColorBrush(Color.FromRgb(0xD1, 0x34, 0x38));

    private readonly AppSettings _settings = AppSettings.Load();
    private readonly DispatcherTimer _statusTimer;
    private readonly UserPreferenceChangedEventHandler _prefHandler;
    private UpdateInfo? _availableUpdate;
    private bool _loading = true;

    private AppSettings S => _settings;

    public SettingsWindow()
    {
        InitializeComponent();
        _prefHandler = (_, _) => Dispatcher.BeginInvoke(() => WinTheme.ApplyWindowChrome(new WindowInteropHelper(this).Handle));
        _statusTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(500) };
        _statusTimer.Tick += (_, _) => RefreshLiveStatus();

        SourceInitialized += (_, _) => WinTheme.ApplyWindowChrome(new WindowInteropHelper(this).Handle);
        Loaded += OnLoaded;
        Closed += (_, _) =>
        {
            _statusTimer.Stop();
            SystemEvents.UserPreferenceChanged -= _prefHandler;
        };
        SystemEvents.UserPreferenceChanged += _prefHandler;
    }

    private void RefreshLiveStatus()
    {
        var s = AppIpc.ReadLiveStatus();
        LiveStatus.Text = string.IsNullOrEmpty(s) ? "" : "Right now: " + s;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        _loading = true;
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
        Fill(IdleCombo, IdleChoices, S.IdleMinutes, m => m == 1 ? "1 minute" : $"{m} minutes");
        Fill(AttemptsCombo, AttemptChoices, S.MaxAttempts, a => $"{a} attempts");
        Fill(BatteryPercentCombo, BatteryChoices, S.BatteryGuardPercent, b => $"{b}%");
        FillStrings(FadeSpeedCombo, FadeChoices, S.FadeSpeed);
        FillStrings(ClockCornerCombo, CornerChoices, S.ClockCorner);
        HelloHotkeyBox.Text = S.HelloHotkey.ToString();
        ShowcaseHotkeyBox.Text = S.ShowcaseHotkey.ToString();
        UpdateEnabledState();
        RefreshStatus();
        RefreshPower();
        RefreshLiveStatus();
        _statusTimer.Start();

        if (!S.HasPassword)
        {
            PasswordStatus.Text = "Choose a password to turn protection on.";
            PasswordStatus.Foreground = Warn;
            NewPassword.Focus();
        }
        else
        {
            PasswordStatus.Text = "✓  A password is set. Enter a new one above to change it.";
            PasswordStatus.Foreground = Good;
        }

        HelloStatus.Text = await WindowsHello.DescribeAvailabilityAsync();
        StartupCheck.IsChecked = await Task.Run(StartupManager.IsEnabled);
        _loading = false;

        _ = CheckUpdatesAsync(silent: true);
    }

    private static void Fill(ComboBox combo, int[] values, int current, Func<int, string> label)
    {
        combo.Items.Clear();
        bool found = false;
        foreach (var v in values)
        {
            var item = new ComboBoxItem { Content = label(v), Tag = v };
            combo.Items.Add(item);
            if (v == current) { combo.SelectedItem = item; found = true; }
        }
        if (!found)
        {
            var item = new ComboBoxItem { Content = label(current), Tag = current };
            combo.Items.Add(item);
            combo.SelectedItem = item;
        }
    }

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
        RefreshStatus();
    }

    private void RefreshStatus()
    {
        if (!S.HasPassword)
        {
            StatusDot.Fill = Warn;
            StatusText.Text = "Set a password to get started";
        }
        else if (S.AutoLockEnabled)
        {
            StatusDot.Fill = Good;
            StatusText.Text = $"Protected · starts automatically after {S.IdleMinutes} min idle";
        }
        else
        {
            StatusDot.Fill = Good;
            StatusText.Text = $"Ready · start it with {S.ShowcaseHotkey} or from the tray";
        }
        StartButton.IsEnabled = S.HasPassword;
        FooterHint.Text = $"{UpdateChecker.CurrentVersionDisplay}  ·  {S.HelloHotkey} fingerprint / PIN  ·  Win + L backup lock";
    }

    private void RefreshPower()
    {
        var warnings = PowerCheck.GetWarnings(S.IdleMinutes);
        PowerList.ItemsSource = warnings;
        PowerList.Visibility = warnings.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        PowerOk.Visibility = warnings.Count > 0 ? Visibility.Collapsed : Visibility.Visible;
        if (warnings.Count > 0)
        {
            PowerHeaderText.Text = $"Screen power check ({warnings.Count} warning{(warnings.Count == 1 ? "" : "s")}) & tips";
            PowerExpander.IsExpanded = true;
        }
        else
        {
            PowerHeaderText.Text = "Screen power check (all good) & tips";
        }
    }

    private void UpdateEnabledState()
    {
        bool auto = AutoLockCheck.IsChecked == true;
        IdleCombo.IsEnabled = auto;
        FullscreenCheck.IsEnabled = auto;
        VideoBusyCheck.IsEnabled = auto;
        AudioCheck.IsEnabled = auto;
        CountdownCheck.IsEnabled = auto;

        BatteryPercentCombo.IsEnabled = BatteryGuardCheck.IsChecked == true;

        bool clock = AmbientClockCheck.IsChecked == true;
        ClockCornerCombo.IsEnabled = clock;
        Clock24HourCheck.IsEnabled = clock;
    }

    // ---- Password ----------------------------------------------------------

    private void RevealPassword_Changed(object sender, RoutedEventArgs e)
    {
        bool show = RevealPasswordBtn.IsChecked == true;
        if (show)
        {
            NewPasswordVisible.Text = NewPassword.Password;
            ConfirmPasswordVisible.Text = ConfirmPassword.Password;
            NewPassword.Visibility = ConfirmPassword.Visibility = Visibility.Collapsed;
            NewPasswordVisible.Visibility = ConfirmPasswordVisible.Visibility = Visibility.Visible;
        }
        else
        {
            NewPassword.Password = NewPasswordVisible.Text;
            ConfirmPassword.Password = ConfirmPasswordVisible.Text;
            NewPasswordVisible.Visibility = ConfirmPasswordVisible.Visibility = Visibility.Collapsed;
            NewPassword.Visibility = ConfirmPassword.Visibility = Visibility.Visible;
        }
    }

    private void Password_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter) return;
        if (sender == NewPassword) ConfirmPassword.Focus();
        else if (sender == NewPasswordVisible) ConfirmPasswordVisible.Focus();
        else SavePassword_Click(sender, e);
    }

    private void SavePassword_Click(object sender, RoutedEventArgs e)
    {
        bool revealed = RevealPasswordBtn.IsChecked == true;
        var p1 = revealed ? NewPasswordVisible.Text : NewPassword.Password;
        var p2 = revealed ? ConfirmPasswordVisible.Text : ConfirmPassword.Password;

        if (p1.Length < 4)
        {
            SetPasswordStatus("Use at least 4 characters.", Bad);
            return;
        }
        if (p1 != p2)
        {
            SetPasswordStatus("The two passwords don't match.", Bad);
            return;
        }
        if (p1.Trim().Length == 0)
        {
            SetPasswordStatus("The password can't be only spaces.", Bad);
            return;
        }

        S.SetPassword(p1);
        Save();
        NewPassword.Clear();
        ConfirmPassword.Clear();
        NewPasswordVisible.Clear();
        ConfirmPasswordVisible.Clear();
        RevealPasswordBtn.IsChecked = false;
        SetPasswordStatus("✓  Password saved. Protection is on.", Good);
    }

    private void SetPasswordStatus(string text, Brush brush)
    {
        PasswordStatus.Text = text;
        PasswordStatus.Foreground = brush;
    }

    // ---- Options -----------------------------------------------------------

    private void Option_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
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
        if (IdleCombo.SelectedItem is ComboBoxItem { Tag: int idle }) S.IdleMinutes = idle;
        if (AttemptsCombo.SelectedItem is ComboBoxItem { Tag: int att }) S.MaxAttempts = att;
        if (BatteryPercentCombo.SelectedItem is ComboBoxItem { Tag: int batt }) S.BatteryGuardPercent = batt;
        if (FadeSpeedCombo.SelectedItem is ComboBoxItem { Tag: string fade }) S.FadeSpeed = fade;
        if (ClockCornerCombo.SelectedItem is ComboBoxItem { Tag: string corner }) S.ClockCorner = corner;
        UpdateEnabledState();
        Save();
        RefreshPower();
    }

    private void HotkeyBox_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        e.Handled = true;
        var box = (TextBox)sender;
        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        if (key is Key.LeftCtrl or Key.RightCtrl or Key.LeftAlt or Key.RightAlt or Key.LeftShift
            or Key.RightShift or Key.LWin or Key.RWin or Key.Tab or Key.ImeProcessed or Key.DeadCharProcessed)
            return;

        var mods = Keyboard.Modifiers;
        var hk = new Hotkey(
            mods.HasFlag(ModifierKeys.Control),
            mods.HasFlag(ModifierKeys.Alt),
            mods.HasFlag(ModifierKeys.Shift),
            KeyInterop.VirtualKeyFromKey(key));

        bool isHello = (string)box.Tag == "hello";
        if (!hk.IsValid)
        {
            SetHotkeyStatus(isHello, "Use Ctrl and/or Alt together with another key.", Bad);
            return;
        }
        if (hk.Ctrl && hk.Alt && key == Key.Delete)
        {
            SetHotkeyStatus(isHello, "Ctrl + Alt + Del is reserved by Windows.", Bad);
            return;
        }
        var other = isHello ? S.ShowcaseHotkey : S.HelloHotkey;
        if (other.Matches(hk.Key, hk.Ctrl, hk.Alt, hk.Shift))
        {
            SetHotkeyStatus(isHello, "That shortcut is already used for the other action.", Bad);
            return;
        }

        if (isHello)
        {
            S.HelloHotkey = hk;
            box.Text = hk.ToString();
            SetHotkeyStatus(true, "✓  Saved. Remember this shortcut.", Good);
        }
        else
        {
            // Probe hotkey availability if changed from current saved shortcut.
            if (!S.ShowcaseHotkey.Matches(hk.Key, hk.Ctrl, hk.Alt, hk.Shift))
            {
                var hwnd = new WindowInteropHelper(this).Handle;
                const int probeId = 0x5754;
                if (!Native.RegisterHotKey(hwnd, probeId, hk.NativeModifiers, (uint)hk.Key))
                {
                    SetHotkeyStatus(false, "Another app already uses that shortcut. Try a different one.", Bad);
                    return;
                }
                Native.UnregisterHotKey(hwnd, probeId);
            }
            S.ShowcaseHotkey = hk;
            box.Text = hk.ToString();
            SetHotkeyStatus(false, "✓  Saved.", Good);
        }
        Save();
    }

    private void SetHotkeyStatus(bool hello, string text, Brush brush)
    {
        var target = hello ? HelloStatus : HotkeyStatus;
        target.Text = text;
        target.Foreground = brush;
    }

    private async void TestHello_Click(object sender, RoutedEventArgs e)
    {
        TestHelloButton.IsEnabled = false;
        HelloStatus.Foreground = SystemColors.GrayTextBrush;
        HelloStatus.Text = "Waiting for Windows Hello…";
        try
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            bool ok = await WindowsHello.TestForHandleAsync(hwnd, "Test fingerprint / PIN unlock for Wallpaper Showcase", TimeSpan.FromSeconds(30));
            if (ok) SetHotkeyStatus(true, "✓  Verified. Fingerprint / PIN unlock works.", Good);
            else SetHotkeyStatus(true, "Not verified. " + await WindowsHello.DescribeAvailabilityAsync(), Warn);
        }
        finally
        {
            TestHelloButton.IsEnabled = true;
            Activate();
        }
    }

    // ---- Startup -----------------------------------------------------------

    private async void Startup_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        bool enable = StartupCheck.IsChecked == true;
        StartupCheck.IsEnabled = false;
        try
        {
            await Task.Run(() => { if (enable) StartupManager.Enable(); else StartupManager.Disable(); });
            StartupStatus.Text = enable ? "✓  Will start when you sign in." : "Won't start automatically.";
            StartupStatus.Foreground = enable ? Good : SystemColors.GrayTextBrush;
        }
        catch (Exception ex)
        {
            StartupStatus.Text = "Couldn't update startup: " + ex.Message;
            StartupStatus.Foreground = Bad;
            _loading = true;
            StartupCheck.IsChecked = !enable;
            _loading = false;
        }
        finally
        {
            StartupCheck.IsEnabled = true;
        }
    }

    // ---- Updates -----------------------------------------------------------

    private async Task CheckUpdatesAsync(bool silent)
    {
        if (!silent)
        {
            CheckUpdatesBtn.IsEnabled = false;
            CheckUpdatesBtn.Content = "Checking…";
        }
        try
        {
            var info = await UpdateChecker.CheckAsync();
            if (info != null)
            {
                _availableUpdate = info;
                UpdateBannerText.Text = $"Wallpaper Showcase {info.Tag} is available (you have {UpdateChecker.CurrentVersionDisplay})";
                UpdateBanner.Visibility = Visibility.Visible;
                CheckUpdatesBtn.Content = $"Update {info.Tag}";
            }
            else if (!silent)
            {
                CheckUpdatesBtn.Content = "Up to date ✓";
                await Task.Delay(2500);
                CheckUpdatesBtn.Content = "Check for updates";
            }
        }
        finally
        {
            CheckUpdatesBtn.IsEnabled = true;
        }
    }

    private async void CheckUpdates_Click(object sender, RoutedEventArgs e)
    {
        if (_availableUpdate != null)
        {
            UpdateNow_Click(sender, e);
            return;
        }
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

    // ---- Misc --------------------------------------------------------------

    private void Start_Click(object sender, RoutedEventArgs e)
    {
        AppIpc.Signal(AppIpc.StartNowEvent);
        Close();
    }

    private void OpenPower_Click(object sender, RoutedEventArgs e)
    {
        try { Process.Start(new ProcessStartInfo("ms-settings:powersleep") { UseShellExecute = true }); }
        catch { }
    }

    private void Recheck_Click(object sender, RoutedEventArgs e) => RefreshPower();

    private void Close_Click(object sender, RoutedEventArgs e) => Close();
}
