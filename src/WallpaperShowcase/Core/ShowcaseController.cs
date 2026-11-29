using System;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32;
using WallpaperShowcase.Interop;
using WallpaperShowcase.UI;

namespace WallpaperShowcase.Core;

/// <summary>
/// Orchestrates a showcase session: input lock, stage, notification suppression, battery guard,
/// optional ambient clock, password / Windows Hello unlock, emergency Win+L backup, and tamper watchdog.
/// Zero WPF dependency.
/// </summary>
public sealed class ShowcaseController
{
    private const int VK_RETURN = 0x0D, VK_BACK = 0x08, VK_CAPITAL = 0x14, VK_ESCAPE = 0x1B;
    private const int MaxBuffer = 256;
    private const long BufferResetMs = 20_000;
    private const long LockGiveUpMs = 4_000;

    private AppSettings _settings;
    private readonly SynchronizationContext _ui;
    private readonly Action _onMemoryTrim;
    private readonly InputBlocker _blocker;
    private readonly DesktopStage _stage = new();
    private readonly NotificationGuard _notifications = new();
    private readonly AmbientClock _clock = new();
    private readonly System.Windows.Forms.Timer _watch;
    private readonly StringBuilder _buffer = new();
    private readonly SessionSwitchEventHandler _sessionHandler;
    private readonly EventHandler _displayHandler;
    private readonly PowerModeChangedEventHandler _powerHandler;

    private long _lastKeyTick;
    private int _attempts;
    private bool _verifying;
    private bool _pendingSubmit;
    private bool _pendingSubmitCapsLock;
    private bool _helloActive;
    private bool _sawSecureDuringHello;
    private bool _sawSecureDesktop;
    private bool _lockRequested;
    private long _lockRequestedTick;
    private bool _transitioning;
    private string? _pendingStopReason;
    private int _secureReadings;
    private long _lastLockCall;
    private int _tickCount;
    private CancellationTokenSource? _helloCts;

    public ShowcaseController(AppSettings settings, SynchronizationContext ui, Action onMemoryTrim)
    {
        _settings = settings;
        _ui = ui;
        _onMemoryTrim = onMemoryTrim;
        _blocker = new InputBlocker(
            onKey: k => _ui.Post(_ => OnKey(k), null),
            onEmergencyLock: () => _ui.Post(_ => RequestWindowsLock("Win + L backup"), null),
            onHelloEscape: () => { try { _helloCts?.Cancel(); } catch { } });
        _watch = new System.Windows.Forms.Timer { Interval = 150 };
        _watch.Tick += (_, _) => OnWatch();
        _sessionHandler = (_, e) => _ui.Post(_ => OnSessionSwitch(e.Reason), null);
        _displayHandler = (_, _) => _ui.Post(_ =>
        {
            if (IsActive && !_helloActive && !IsSessionLocked)
            {
                try { _stage.Enforce(); } catch { }
                _clock.Reposition();
            }
        }, null);
        _powerHandler = (_, e) =>
        {
            if (e.Mode == PowerModes.StatusChange)
                _ui.Post(_ => OnPowerStatusChanged(), null);
            else if (e.Mode == PowerModes.Resume)
                _ = WindowsHello.WarmUpAsync();
        };
        SystemEvents.SessionSwitch += _sessionHandler;
        SystemEvents.DisplaySettingsChanged += _displayHandler;
        SystemEvents.PowerModeChanged += _powerHandler;
        LastEndedTick = Environment.TickCount64;
    }

    public void UpdateSettings(AppSettings settings) => _settings = settings;

    public bool IsActive { get; private set; }
    public bool IsSessionLocked { get; private set; }
    public long LastEndedTick { get; private set; }
    public event EventHandler? StateChanged;

    // ---- Battery & awake helpers -------------------------------------------

    private bool IsBatteryCriticallyLow(out int percent)
    {
        percent = 100;
        if (!_settings.BatteryGuardEnabled) return false;
        if (!Native.GetSystemPowerStatus(out var pwr)) return false;
        if (pwr.BatteryFlag == 128 || pwr.BatteryLifePercent == 255) return false; // desktop or unknown
        if (pwr.ACLineStatus != 0) return false; // plugged in
        percent = pwr.BatteryLifePercent;
        return percent <= _settings.BatteryGuardPercent;
    }

    private void ApplyKeepAwake()
    {
        bool shouldKeepDisplayAwake = true;
        if (_settings.KeepAwakeOnlyWhenPluggedIn
            && Native.GetSystemPowerStatus(out var pwr)
            && pwr.BatteryFlag != 128
            && pwr.ACLineStatus == 0)
        {
            shouldKeepDisplayAwake = false;
        }

        uint flags = shouldKeepDisplayAwake
            ? Native.ES_CONTINUOUS | Native.ES_SYSTEM_REQUIRED | Native.ES_DISPLAY_REQUIRED
            : Native.ES_CONTINUOUS;
        Native.SetThreadExecutionState(flags);
    }

    private void OnPowerStatusChanged()
    {
        if (!IsActive || IsSessionLocked) return;
        ApplyKeepAwake();
        if (IsBatteryCriticallyLow(out int pct))
        {
            Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
            RequestWindowsLock($"battery low ({pct}%)");
        }
    }

    private (int fadeIn, int fadeOut) GetFadeDurations(bool entering) => _settings.FadeSpeed switch
    {
        "Instant" => (0, 0),
        "Cinematic" => entering ? (260, 400) : (180, 300),
        _ => entering ? (140, 220) : (110, 190),
    };

    // ---- Start / stop ------------------------------------------------------

    public bool Start()
    {
        if (IsActive || _transitioning || !_settings.HasPassword || IsSessionLocked) return false;

        // If battery is already below the configured guard threshold, lock Windows directly
        // so the display can turn off and save battery instead of showcasing.
        if (IsBatteryCriticallyLow(out int pct))
        {
            Logger.Write($"Battery low ({pct}%) before showcase: locking Windows");
            Native.LockWorkStation();
            LastEndedTick = Environment.TickCount64;
            return false;
        }

        _ = StartSmoothAsync();
        return true;
    }

    private async Task StartSmoothAsync()
    {
        IsActive = true;
        _transitioning = true;
        _pendingStopReason = null;
        _attempts = 0;
        _pendingSubmit = false;
        _buffer.Clear();
        _sawSecureDesktop = false;
        _lockRequested = false;
        _secureReadings = 0;
        Logger.Write("Showcase started");

        ApplyKeepAwake();
        if (_settings.HideNotificationsWhileLocked) _notifications.Suppress();
        _blocker.Start();
        // Start tamper watchdog immediately so Ctrl+Alt+Del is caught even during the enter crossfade.
        _watch.Start();

        try
        {
            var (fadeIn, fadeOut) = GetFadeDurations(entering: true);
            if (fadeIn == 0 && fadeOut == 0)
                _stage.Enter();
            else
                await TransitionVeil.RunAsync(() => _stage.Enter(), fadeIn, fadeOut, settleMs: 40);
        }
        catch (Exception ex)
        {
            Logger.Write("Enter transition: " + ex.Message);
        }

        _transitioning = false;
        if (!IsActive) return;

        if (_settings.ShowAmbientClock)
            _clock.Show(
                _settings.ClockCorner,
                _settings.ClockUse24Hour,
                _settings.ClockSize,
                _settings.ClockOpacity,
                _settings.ClockShowSeconds,
                _settings.ClockFont);

        StateChanged?.Invoke(this, EventArgs.Empty);

        if (_pendingStopReason is string pending)
        {
            _pendingStopReason = null;
            Stop(pending);
        }
    }

    public void Stop(string reason)
    {
        if (!IsActive) return;
        if (_transitioning)
        {
            _pendingStopReason ??= reason;
            return;
        }
        _ = StopSmoothAsync(reason, useVeil: reason != "Windows unlocked");
    }

    private async Task StopSmoothAsync(string reason, bool useVeil)
    {
        _transitioning = true;
        _pendingStopReason = null;
        _pendingSubmit = false;
        _lockRequested = false;
        _watch.Stop();
        _blocker.Stop();
        _clock.Hide();
        WrongPasswordPulse.HideImmediate();

        try
        {
            var (fadeIn, fadeOut) = GetFadeDurations(entering: false);
            if (useVeil && (fadeIn > 0 || fadeOut > 0))
                await TransitionVeil.RunAsync(() => _stage.Exit(), fadeIn, fadeOut, settleMs: 55);
            else
                _stage.Exit();
        }
        catch (Exception ex)
        {
            Logger.Write("Exit transition: " + ex.Message);
            try { _stage.Exit(); } catch { }
        }

        _notifications.Restore();
        Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
        _buffer.Clear();
        IsActive = false;
        _transitioning = false;
        LastEndedTick = Environment.TickCount64;
        Logger.Write("Showcase ended: " + reason);
        StateChanged?.Invoke(this, EventArgs.Empty);
        _onMemoryTrim();
    }

    /// <summary>Last-resort cleanup (crash / exit). Never throws.</summary>
    public void EmergencyStop()
    {
        _lockRequested = false;
        _pendingStopReason = null;
        _pendingSubmit = false;
        _buffer.Clear();
        try { WrongPasswordPulse.HideImmediate(); } catch { }
        try { SystemEvents.SessionSwitch -= _sessionHandler; } catch { }
        try { SystemEvents.DisplaySettingsChanged -= _displayHandler; } catch { }
        try { SystemEvents.PowerModeChanged -= _powerHandler; } catch { }
        try { _watch.Stop(); _watch.Dispose(); } catch { }
        try { _blocker.Dispose(); } catch { }
        try { _clock.Dispose(); } catch { }
        try { if (IsActive) _stage.Exit(); else Native.ClipCursor(IntPtr.Zero); } catch { }
        try { _notifications.Restore(); } catch { }
        try { Native.SetThreadExecutionState(Native.ES_CONTINUOUS); } catch { }
        IsActive = false;
        _transitioning = false;
    }

    // ---- Keys --------------------------------------------------------------

    private void OnKey(CapturedKey k)
    {
        if (!IsActive || _helloActive || _lockRequested) return;

        // Instant visual feedback when toggling Caps Lock while locked (keyboard LED stays synced too).
        if (k.VirtualKey == VK_CAPITAL)
        {
            if (k.CapsLock) WrongPasswordPulse.ShowCapsLockNotice();
            else WrongPasswordPulse.HideCapsLockNotice();
            return;
        }

        if (!_transitioning && _settings.HelloHotkey.Matches(k.VirtualKey, k.Ctrl, k.Alt, k.Shift, k.Win))
        {
            _buffer.Clear();
            WrongPasswordPulse.HideImmediate();
            _ = RunHelloAsync();
            return;
        }

        long now = Environment.TickCount64;
        if (now - _lastKeyTick > BufferResetMs) _buffer.Clear();
        _lastKeyTick = now;

        switch (k.VirtualKey)
        {
            case VK_RETURN:
                Submit(k.CapsLock);
                break;
            case VK_BACK:
                if (_buffer.Length > 0) _buffer.Length--;
                break;
            case VK_ESCAPE:
                _buffer.Clear();
                _pendingSubmit = false;
                _blocker.ResetModifiers();
                WrongPasswordPulse.HideImmediate();
                break;
            default:
                if (k.Character is char c && _buffer.Length < MaxBuffer)
                {
                    _buffer.Append(c);
                    // Quietly warn while typing if Caps Lock is on so the user never burns attempts blindly.
                    if (k.CapsLock) WrongPasswordPulse.ShowCapsLockNotice();
                    else WrongPasswordPulse.HideCapsLockNotice();
                }
                break;
        }
    }

    private void Submit(bool capsLockOn)
    {
        if (_buffer.Length == 0) return;
        if (_verifying)
        {
            // Queue fast back-to-back Enter presses instead of dropping them during PBKDF2 (~60ms).
            _pendingSubmit = true;
            _pendingSubmitCapsLock = capsLockOn;
            return;
        }

        var attempt = _buffer.ToString();
        _buffer.Clear();
        _pendingSubmit = false;
        _verifying = true;
        var settings = _settings;
        Task.Run(() => settings.VerifyPassword(attempt)).ContinueWith(t =>
        {
            _ui.Post(_ =>
            {
                _verifying = false;
                if (!IsActive) return;
                if (t.Status == TaskStatus.RanToCompletion && t.Result)
                {
                    _pendingSubmit = false;
                    WrongPasswordPulse.HideImmediate();
                    Stop("password");
                    return;
                }
                _attempts++;
                int remaining = Math.Max(0, _settings.MaxAttempts - _attempts);
                Logger.Write($"Wrong password ({_attempts}/{_settings.MaxAttempts})");
                if (_attempts >= _settings.MaxAttempts)
                {
                    // Security: keep _attempts at limit until Windows confirms SessionLock or clean unlock
                    // so a transient LockWorkStation failure can never grant a fresh set of attempts.
                    _pendingSubmit = false;
                    WrongPasswordPulse.HideImmediate();
                    RequestWindowsLock("too many wrong passwords");
                }
                else
                {
                    WrongPasswordPulse.ShowWrongPassword(remaining, _settings.MaxAttempts, capsLockOn);
                    if (_pendingSubmit && _buffer.Length > 0)
                    {
                        bool nextCaps = _pendingSubmitCapsLock;
                        _pendingSubmit = false;
                        Submit(nextCaps);
                    }
                }
            }, null);
        });
    }

    private async Task RunHelloAsync()
    {
        if (_helloActive) return;
        _helloActive = true;
        _sawSecureDuringHello = false;
        _helloCts = new CancellationTokenSource();
        _blocker.HelloMode = true;
        _clock.SetVisible(false);
        WrongPasswordPulse.ShowHelloOpening();

        HelloOutcome outcome = HelloOutcome.Unavailable;
        try
        {
            outcome = await WindowsHello.VerifyGuardedAsync(
                message: "Unlock Wallpaper Showcase",
                stage: _stage,
                setHelloMouseBounds: (allowed, rect) => _blocker.SetHelloMouseBounds(allowed, rect),
                onDialogVisible: () => _ui.Post(_ => WrongPasswordPulse.HideHelloOpening(), null),
                onRefreshing: () => _ui.Post(_ => WrongPasswordPulse.ShowHelloRefreshing(), null),
                escapeToken: _helloCts.Token,
                timeout: TimeSpan.FromSeconds(20));
        }
        catch (Exception ex)
        {
            Logger.Write("Hello failed: " + ex.Message);
        }
        finally
        {
            _helloActive = false;
            _blocker.HelloMode = false;
            WrongPasswordPulse.HideHelloOpening();
            _helloCts?.Dispose();
            _helloCts = null;
            _buffer.Clear();
        }

        if (!IsActive) return;

        if (outcome == HelloOutcome.Verified)
        {
            Stop("Windows Hello");
        }
        else if (outcome == HelloOutcome.Tampered || _sawSecureDuringHello)
        {
            RequestWindowsLock("Windows Hello focus tampered or retries exhausted");
        }
        else
        {
            // Esc / Win / Cancel / offline fallback: return cleanly to the locked wallpaper,
            // dismiss any Start Menu flyout by focusing Progman, and re-enforce the stage.
            _stage.DismissStartAndEnforce();
            if (_settings.ShowAmbientClock) _clock.SetVisible(true);
            if (outcome == HelloOutcome.Unavailable)
                WrongPasswordPulse.ShowHelloUnavailable();
        }
    }

    // ---- Watchdog ----------------------------------------------------------

    private void OnWatch()
    {
        if (!IsActive) return;
        long now = Environment.TickCount64;

        if (_lockRequested && !IsSessionLocked)
        {
            if (now - _lockRequestedTick > LockGiveUpMs)
            {
                Logger.Write("Windows did not lock; continuing showcase");
                _lockRequested = false;
            }
            else
            {
                if (now - _lastLockCall > 250)
                {
                    _lastLockCall = now;
                    Native.LockWorkStation();
                }
                return;
            }
        }

        bool secure = !IsInputDesktopDefault();

        if (_helloActive)
        {
            if (secure) _sawSecureDuringHello = true;
            return;
        }

        _secureReadings = secure ? _secureReadings + 1 : 0;
        if (_secureReadings >= 1)
        {
            _sawSecureDesktop = true;
            if (!IsSessionLocked) RequestWindowsLock("secure desktop (Ctrl+Alt+Del)");
        }
        else if (_sawSecureDesktop)
        {
            _sawSecureDesktop = false;
            if (!IsSessionLocked) RequestWindowsLock("returned from secure desktop");
        }

        _tickCount++;

        // Every ~1s: enforce desktop stage and hide any stray notification banners (skip while crossfading).
        if (_tickCount % 7 == 0 && !IsSessionLocked && !_transitioning)
        {
            try
            {
                _stage.Enforce();
                if (_settings.HideNotificationsWhileLocked) NotificationGuard.HideVisibleToastBanners();
            }
            catch (Exception ex)
            {
                Logger.Write("Enforce: " + ex.Message);
            }
        }

        // Every ~10s: check laptop battery guard.
        if (_tickCount % 67 == 0 && !IsSessionLocked && IsBatteryCriticallyLow(out int pct))
        {
            Native.SetThreadExecutionState(Native.ES_CONTINUOUS);
            RequestWindowsLock($"battery low ({pct}%)");
        }

        // Every ~4 min while locked: silently keep WinRT UserConsentVerifier & biometric availability
        // warm (zero UI, zero focus change) so Windows Hello stays snappy even after hours locked.
        if (_tickCount % 1600 == 0 && !IsSessionLocked && !_helloActive)
            _ = WindowsHello.WarmUpAsync();
    }

    private static bool IsInputDesktopDefault()
    {
        var h = Native.OpenInputDesktop(0, false, 0x0001);
        if (h == IntPtr.Zero) return false;
        try
        {
            var sb = new StringBuilder(64);
            if (!Native.GetUserObjectInformation(h, Native.UOI_NAME, sb, sb.Capacity * 2, out _)) return true;
            return string.Equals(sb.ToString(), "Default", StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Native.CloseDesktop(h);
        }
    }

    private void RequestWindowsLock(string reason)
    {
        if (!_lockRequested)
        {
            Logger.Write("Locking Windows: " + reason);
            _lockRequestedTick = Environment.TickCount64;
        }
        _lockRequested = true;
        _lastLockCall = Environment.TickCount64;
        Native.LockWorkStation();
    }

    private void OnSessionSwitch(SessionSwitchReason reason)
    {
        switch (reason)
        {
            case SessionSwitchReason.SessionLock:
            case SessionSwitchReason.ConsoleDisconnect:
            case SessionSwitchReason.RemoteDisconnect:
                IsSessionLocked = true;
                _attempts = 0;
                _lockRequested = false;
                _pendingSubmit = false;
                _buffer.Clear();
                WrongPasswordPulse.HideImmediate();
                break;
            case SessionSwitchReason.SessionUnlock:
            case SessionSwitchReason.ConsoleConnect:
            case SessionSwitchReason.SessionLogon:
                IsSessionLocked = false;
                _lockRequested = false;
                _sawSecureDesktop = false;
                _secureReadings = 0;
                if (IsActive) Stop("Windows unlocked");
                break;
        }
    }
}
