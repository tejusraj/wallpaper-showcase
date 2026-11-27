using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using WallpaperShowcase.Core;

namespace WallpaperShowcase.UI;

/// <summary>
/// Reusable shortcut editor row used by both "Start showcase" and "Unlock with Windows Hello".
/// Handles idle display, live recording with real-time modifier chips, pulsing missing-key slot,
/// AltGr filtering, repeat suppression, reduced-motion animations, inline 150ms fade validation,
/// and brief green commit feedback.
/// </summary>
public partial class ShortcutRecorderControl : UserControl
{
    private const long AltGrInjectionWindowMs = 35;

    private static readonly SolidColorBrush ChipHoverBg = CreateFrozenBrush(0x25, 0x29, 0x31);
    private static readonly SolidColorBrush ChipHoverBorder = CreateFrozenBrush(0x3B, 0x42, 0x4E);
    private static readonly CubicEase EaseOutCubic = CreateFrozenEase();

    private static SolidColorBrush CreateFrozenBrush(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    private static CubicEase CreateFrozenEase()
    {
        var e = new CubicEase { EasingMode = EasingMode.EaseOut };
        e.Freeze();
        return e;
    }

    private readonly DispatcherTimer _savedFeedbackTimer;
    private Hotkey _currentHotkey = AppSettings.DefaultShowcaseHotkey;
    private Hotkey _defaultHotkey = AppSettings.DefaultShowcaseHotkey;

    // Live keyboard / AltGr tracking during recording
    private bool _physicalLeftCtrl;
    private bool _physicalRightCtrl;
    private bool _altGrActive;
    private long _leftCtrlDownTick;
    private string _lastFeedbackKey = "";

    public ShortcutRecorderControl()
    {
        InitializeComponent();
        _savedFeedbackTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _savedFeedbackTimer.Tick += (_, _) =>
        {
            _savedFeedbackTimer.Stop();
            ClearFeedback();
        };
        Unloaded += (_, _) => _savedFeedbackTimer.Stop();
    }

    public string Title
    {
        get => RowTitle.Text;
        set
        {
            RowTitle.Text = value;
            ChangeBtn.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, $"Change {value} shortcut");
            ResetBtn.SetValue(System.Windows.Automation.AutomationProperties.NameProperty, $"Reset {value} shortcut to default");
        }
    }

    public string Description
    {
        get => RowDescription.Text;
        set => RowDescription.Text = value;
    }

    public Geometry? IconGeometry
    {
        get => RowIcon.Content as Geometry;
        set => RowIcon.Content = value;
    }

    public string OtherActionName { get; set; } = "";
    public Func<Hotkey>? OtherHotkeyProvider { get; set; }

    /// <summary>
    /// Optional OS-level probe run before committing (e.g. RegisterHotKey check for global shortcuts).
    /// Return null/empty if registration succeeds, or an error message to stay in recording mode &amp; roll back.
    /// </summary>
    public Func<Hotkey, string?>? CommitGuard { get; set; }

    public bool IsRecording { get; private set; }
    public bool ContainsMouse => IsMouseOver;
    public Hotkey CurrentHotkey => _currentHotkey;
    public Hotkey DefaultHotkey => _defaultHotkey;

    public event Action<ShortcutRecorderControl>? RecordingStarting;
    public event Action<ShortcutRecorderControl>? RecordingEnded;
    public event Action<Hotkey>? ShortcutCommitted;
    public event Action<Hotkey>? ShortcutReset;

    private static bool ReduceMotion => !SystemParameters.ClientAreaAnimation;
    private Brush BrushSuccess => (Brush)FindResource("Brush.Success");
    private Brush BrushError => (Brush)FindResource("Brush.Error");
    private Brush BrushAccent => (Brush)FindResource("Brush.Accent");
    private Brush BrushTextSecondary => (Brush)FindResource("Brush.TextSecondary");
    private Brush BrushTextMuted => (Brush)FindResource("Brush.TextMuted");
    private Geometry IconCheckCircle => (Geometry)FindResource("Icon.CheckCircle");
    private Geometry IconXCircle => (Geometry)FindResource("Icon.XCircle");
    private Geometry IconInfo => (Geometry)FindResource("Icon.Info");

    /// <summary>Configures current and default shortcuts and refreshes idle chips, Reset button, and Default hint.</summary>
    public void Bind(Hotkey current, Hotkey defaultHotkey)
    {
        _currentHotkey = current.Clone();
        _defaultHotkey = defaultHotkey.Clone();
        RefreshIdleVisuals();
    }

    /// <summary>
    /// Shared keycap builder (fixed order: Ctrl, Alt, Shift, Win, then key) so Security rows
    /// and Overview button hints render identically from one source of truth.
    /// </summary>
    public static void PopulateKeycaps(StackPanel panel, Hotkey hk, FrameworkElement resourceHost, bool compact = false)
    {
        panel.Children.Clear();
        var parts = hk.ToKeyParts();
        var badgeStyle = (Style)resourceHost.FindResource("KeycapBadge");
        var textStyle = (Style)resourceHost.FindResource("KeycapText");
        var mutedBrush = (Brush)resourceHost.FindResource("Brush.TextMuted");
        var secBrush = (Brush)resourceHost.FindResource("Brush.TextSecondary");

        for (int i = 0; i < parts.Count; i++)
        {
            if (i > 0)
            {
                panel.Children.Add(new TextBlock
                {
                    Text = "+",
                    FontSize = compact ? 10 : 11,
                    Foreground = mutedBrush,
                    VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(compact ? 3 : 4, 0, compact ? 3 : 4, 0),
                });
            }

            var text = new TextBlock { Style = textStyle, Text = parts[i] };
            if (compact)
            {
                text.FontSize = 10.5;
                text.Foreground = secBrush;
            }

            panel.Children.Add(new Border
            {
                Style = badgeStyle,
                Padding = compact ? new Thickness(6, 2, 6, 2) : new Thickness(7, 2.5, 7, 2.5),
                Child = text,
            });
        }
    }

    private void RefreshIdleVisuals()
    {
        PopulateKeycaps(IdleKeycaps, _currentHotkey, this, compact: false);
        bool isCustom = !_currentHotkey.Matches(_defaultHotkey);
        ResetBtn.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
        DefaultHintText.Text = Strings.ShortcutDefaultHint(_defaultHotkey.ToString());
        DefaultHintText.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
    }

    // ---- Idle Interaction --------------------------------------------------

    private void ChipArea_MouseEnter(object sender, MouseEventArgs e)
    {
        ChipAreaBorder.Background = ChipHoverBg;
        ChipAreaBorder.BorderBrush = ChipHoverBorder;
    }

    private void ChipArea_MouseLeave(object sender, MouseEventArgs e)
    {
        ChipAreaBorder.Background = Brushes.Transparent;
        ChipAreaBorder.BorderBrush = Brushes.Transparent;
    }

    private void ChipArea_Click(object sender, MouseButtonEventArgs e) => StartRecording();

    private void Change_Click(object sender, RoutedEventArgs e) => StartRecording();

    private void Cancel_Click(object sender, RoutedEventArgs e) => CancelRecording(restoreFocus: true);

    private void Reset_Click(object sender, RoutedEventArgs e)
    {
        if (IsRecording) CancelRecording(restoreFocus: false);
        var def = _defaultHotkey.Clone();
        var other = OtherHotkeyProvider?.Invoke();
        var check = ShortcutValidator.ValidateShortcut(
            new ShortcutKeys(def.Ctrl, def.Alt, def.Shift, def.Win, def.Key),
            other,
            OtherActionName);
        if (!check.Ok)
        {
            ShowFeedback(check.Message, IconXCircle, BrushError, isError: true);
            return;
        }

        string? guardErr = CommitGuard?.Invoke(def);
        if (!string.IsNullOrEmpty(guardErr))
        {
            ShowFeedback(guardErr, IconXCircle, BrushError, isError: true);
            return;
        }

        _currentHotkey = def;
        RefreshIdleVisuals();
        ClearFeedback();
        PlayCommitFlash();
        ShortcutReset?.Invoke(def);
    }

    // ---- Recording Lifecycle -----------------------------------------------

    public void StartRecording()
    {
        if (IsRecording) return;

        // Notify parent first so any other recording row cancels and daemon hotkeys suspend.
        RecordingStarting?.Invoke(this);

        IsRecording = true;
        _physicalLeftCtrl = false;
        _physicalRightCtrl = false;
        _altGrActive = false;
        _leftCtrlDownTick = 0;

        _savedFeedbackTimer.Stop();
        ClearFeedback();

        IdlePanel.Visibility = Visibility.Collapsed;
        RecordingBox.Visibility = Visibility.Visible;
        if (!ReduceMotion)
        {
            RecordingBox.BeginAnimation(OpacityProperty,
                new DoubleAnimation(0.0, 1.0, TimeSpan.FromMilliseconds(130)) { EasingFunction = EaseOutCubic });
        }
        else
        {
            RecordingBox.Opacity = 1.0;
        }
        RenderLiveModifiers(false, false, false, false);

        // Focus the recording box for keyboard-only flow & screen-reader announcement.
        RecordingBox.Focus();
        Keyboard.Focus(RecordingBox);
    }

    public void CancelRecording(bool restoreFocus = false)
    {
        if (!IsRecording) return;
        ExitRecording(restoreFocus);
        ClearFeedback();
    }

    private void ExitRecording(bool restoreFocus)
    {
        IsRecording = false;
        _physicalLeftCtrl = false;
        _physicalRightCtrl = false;
        _altGrActive = false;

        RecordingBox.Visibility = Visibility.Collapsed;
        IdlePanel.Visibility = Visibility.Visible;
        RefreshIdleVisuals();

        RecordingEnded?.Invoke(this);

        if (restoreFocus)
        {
            ChangeBtn.Focus();
            Keyboard.Focus(ChangeBtn);
        }
    }

    // ---- Keyboard Capture (called from Window PreviewKeyDown / PreviewKeyUp)

    public bool HandlePreviewKeyDown(KeyEventArgs e)
    {
        if (!IsRecording) return false;
        e.Handled = true;

        // Ignore OS key-repeat events while holding a key so validation never flickers or spams.
        if (e.IsRepeat) return true;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;

        // Track physical Ctrl & AltGr injection before reading effective modifiers.
        TrackModifierDown(key);

        var (ctrl, alt, shift, win) = ReadModifiers(keyDown: key);

        // Bare Esc cancels recording cleanly and restores the previous shortcut.
        if (key == Key.Escape && !ctrl && !alt && !shift && !win)
        {
            CancelRecording(restoreFocus: true);
            return true;
        }

        // Ignore IME/dead-key noise
        if (key is Key.ImeProcessed or Key.DeadCharProcessed or Key.None)
            return true;

        // Pure modifier press: update live keycaps and show neutral "Now press a letter..." hint.
        if (IsModifierKey(key))
        {
            RenderLiveModifiers(ctrl, alt, shift, win);
            var hint = ShortcutValidator.ValidateShortcut(
                new ShortcutKeys(ctrl, alt, shift, win, 0),
                OtherHotkeyProvider?.Invoke(),
                OtherActionName);
            if (!string.IsNullOrEmpty(hint.Message))
                ShowFeedback(hint.Message, IconInfo, BrushTextSecondary, isError: false);
            return true;
        }

        // Non-modifier key pressed: validate immediately!
        int vk = KeyInterop.VirtualKeyFromKey(key);
        var candidateKeys = new ShortcutKeys(ctrl, alt, shift, win, vk);
        var result = ShortcutValidator.ValidateShortcut(candidateKeys, OtherHotkeyProvider?.Invoke(), OtherActionName);

        if (!result.Ok)
        {
            ShowFeedback(result.Message, IconXCircle, BrushError, isError: true);
            return true;
        }

        var candidate = candidateKeys.ToHotkey();

        // Check OS registration (for global showcase shortcut) BEFORE mutating or persisting anything.
        string? osError = CommitGuard?.Invoke(candidate);
        if (!string.IsNullOrEmpty(osError))
        {
            ShowFeedback(osError, IconXCircle, BrushError, isError: true);
            return true;
        }

        // Valid & OS-approved -> persist first while hotkeys are suspended, then exit recording,
        // flash green, and show the 2s saved check!
        _currentHotkey = candidate;
        ShortcutCommitted?.Invoke(candidate);
        ExitRecording(restoreFocus: true);
        PlayCommitFlash();
        ShowFeedback(Strings.ShortcutSaved, IconCheckCircle, BrushSuccess, isError: false, autoHideAfter2s: true);
        return true;
    }

    public bool HandlePreviewKeyUp(KeyEventArgs e)
    {
        if (!IsRecording) return false;
        e.Handled = true;

        var key = e.Key == Key.System ? e.SystemKey : e.Key;
        TrackModifierUp(key);

        var (ctrl, alt, shift, win) = ReadModifiers(keyDown: null);
        RenderLiveModifiers(ctrl, alt, shift, win);

        // Update modifier hint live when keys are released (without wiping a freshly shown error).
        if (!ctrl && !alt && !shift && !win)
        {
            if (_lastFeedbackKey.StartsWith("hint:", StringComparison.Ordinal))
                ClearFeedback();
        }
        else if (_lastFeedbackKey.StartsWith("hint:", StringComparison.Ordinal))
        {
            ShowFeedback(Strings.ShortcutOnlyModifierHint, IconInfo, BrushTextSecondary, isError: false);
        }

        return true;
    }

    private void TrackModifierDown(Key key)
    {
        long now = Environment.TickCount64;
        switch (key)
        {
            case Key.LeftCtrl:
                _physicalLeftCtrl = true;
                _leftCtrlDownTick = now;
                break;
            case Key.RightCtrl:
                _physicalRightCtrl = true;
                break;
            case Key.RightAlt:
                // On international Windows keyboard layouts, AltGr synthesizes LeftCtrl immediately
                // before RightAlt (typically 0-5ms apart). Strip the phantom LeftCtrl so AltGr doesn't
                // silently become Ctrl+Alt.
                if (_physicalLeftCtrl && now - _leftCtrlDownTick <= AltGrInjectionWindowMs)
                {
                    _altGrActive = true;
                    _physicalLeftCtrl = false;
                }
                break;
        }
    }

    private void TrackModifierUp(Key key)
    {
        switch (key)
        {
            case Key.LeftCtrl:
                _physicalLeftCtrl = false;
                break;
            case Key.RightCtrl:
                _physicalRightCtrl = false;
                break;
            case Key.RightAlt:
                _altGrActive = false;
                break;
        }
    }

    private (bool Ctrl, bool Alt, bool Shift, bool Win) ReadModifiers(Key? keyDown)
    {
        var mods = Keyboard.Modifiers;
        bool rawCtrl = mods.HasFlag(ModifierKeys.Control) || keyDown is Key.LeftCtrl or Key.RightCtrl;
        bool rawAlt = mods.HasFlag(ModifierKeys.Alt) || keyDown is Key.LeftAlt or Key.RightAlt;
        bool shift = mods.HasFlag(ModifierKeys.Shift) || keyDown is Key.LeftShift or Key.RightShift;
        bool win = Keyboard.IsKeyDown(Key.LWin) || Keyboard.IsKeyDown(Key.RWin) || keyDown is Key.LWin or Key.RWin;

        bool ctrl = rawCtrl && (!_altGrActive || _physicalRightCtrl);
        bool alt = rawAlt || _altGrActive;
        return (ctrl, alt, shift, win);
    }

    private static bool IsModifierKey(Key key) => key is
        Key.LeftCtrl or Key.RightCtrl or
        Key.LeftAlt or Key.RightAlt or
        Key.LeftShift or Key.RightShift or
        Key.LWin or Key.RWin;

    // ---- Live Recording Chips & Pulsing Missing-Key Slot -------------------

    private void RenderLiveModifiers(bool ctrl, bool alt, bool shift, bool win)
    {
        var parts = new List<string>(4);
        if (ctrl) parts.Add("Ctrl");
        if (alt) parts.Add("Alt");
        if (shift) parts.Add("Shift");
        if (win) parts.Add("Win");

        if (parts.Count == 0)
        {
            LiveKeycapsPanel.Children.Clear();
            LiveKeycapsPanel.Visibility = Visibility.Collapsed;
            RecordingPlaceholder.Visibility = Visibility.Visible;
            return;
        }

        RecordingPlaceholder.Visibility = Visibility.Collapsed;
        LiveKeycapsPanel.Visibility = Visibility.Visible;
        LiveKeycapsPanel.Children.Clear();

        var activeBadgeStyle = (Style)FindResource("KeycapBadgeActive");
        var textStyle = (Style)FindResource("KeycapText");

        for (int i = 0; i < parts.Count; i++)
        {
            if (i > 0) LiveKeycapsPanel.Children.Add(MakeAccentPlus());
            LiveKeycapsPanel.Children.Add(new Border
            {
                Style = activeBadgeStyle,
                Child = new TextBlock { Style = textStyle, Text = parts[i], Foreground = BrushAccent },
            });
        }

        LiveKeycapsPanel.Children.Add(MakeAccentPlus());

        // Pulsing "…" slot for the missing non-modifier key (respects Windows reduced-motion)
        var missingSlot = new Border
        {
            Style = activeBadgeStyle,
            MinWidth = 28,
            HorizontalAlignment = HorizontalAlignment.Center,
            Child = new TextBlock
            {
                Style = textStyle,
                Text = "…",
                Foreground = BrushAccent,
                HorizontalAlignment = HorizontalAlignment.Center,
            },
        };
        if (!ReduceMotion)
        {
            var pulse = new DoubleAnimation(1.0, 0.35, TimeSpan.FromMilliseconds(650))
            {
                AutoReverse = true,
                RepeatBehavior = RepeatBehavior.Forever,
                EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut },
            };
            missingSlot.BeginAnimation(OpacityProperty, pulse);
        }
        LiveKeycapsPanel.Children.Add(missingSlot);
    }

    private TextBlock MakeAccentPlus() => new()
    {
        Text = "+",
        FontSize = 11,
        Foreground = BrushAccent,
        Opacity = 0.78,
        VerticalAlignment = VerticalAlignment.Center,
        Margin = new Thickness(4, 0, 4, 0),
    };

    // ---- Feedback Fade (~150ms, zero layout jump) & Green Flash ------------

    private void ShowFeedback(string message, Geometry icon, Brush brush, bool isError, bool autoHideAfter2s = false)
    {
        _savedFeedbackTimer.Stop();
        string key = (isError ? "err:" : autoHideAfter2s ? "ok:" : "hint:") + message;
        if (_lastFeedbackKey == key && FeedbackRow.Opacity > 0.9)
        {
            if (autoHideAfter2s) _savedFeedbackTimer.Start();
            return;
        }
        _lastFeedbackKey = key;

        FeedbackIcon.Content = icon;
        FeedbackIcon.Foreground = brush;
        FeedbackText.Text = message;
        FeedbackText.Foreground = isError ? BrushError : (brush == BrushSuccess ? BrushSuccess : BrushTextSecondary);

        if (ReduceMotion)
        {
            FeedbackRow.BeginAnimation(OpacityProperty, null);
            FeedbackRow.Opacity = 1;
        }
        else
        {
            var fade = new DoubleAnimation(1.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = EaseOutCubic };
            FeedbackRow.BeginAnimation(OpacityProperty, fade);
        }

        if (autoHideAfter2s) _savedFeedbackTimer.Start();
    }

    public void ClearFeedback()
    {
        _savedFeedbackTimer.Stop();
        if (string.IsNullOrEmpty(_lastFeedbackKey)) return;
        _lastFeedbackKey = "";

        if (ReduceMotion)
        {
            FeedbackRow.BeginAnimation(OpacityProperty, null);
            FeedbackRow.Opacity = 0;
        }
        else
        {
            var fade = new DoubleAnimation(0.0, TimeSpan.FromMilliseconds(150)) { EasingFunction = EaseOutCubic };
            FeedbackRow.BeginAnimation(OpacityProperty, fade);
        }
    }

    private void PlayCommitFlash()
    {
        if (ReduceMotion) return;
        CommitFlashOverlay.BeginAnimation(OpacityProperty, null);
        var anim = new DoubleAnimationUsingKeyFrames();
        anim.KeyFrames.Add(new LinearDoubleKeyFrame(1.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(70))));
        anim.KeyFrames.Add(new EasingDoubleKeyFrame(0.0, KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(520)), EaseOutCubic));
        CommitFlashOverlay.BeginAnimation(OpacityProperty, anim);
    }
}
