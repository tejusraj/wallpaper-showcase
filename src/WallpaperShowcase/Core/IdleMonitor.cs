using System;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using WallpaperShowcase.Interop;
using WallpaperShowcase.UI;

namespace WallpaperShowcase.Core;

/// <summary>
/// Starts the showcase after the configured idle period. Uses adaptive polling and zero WPF
/// so CPU and RAM overhead stays near zero while sitting in the system tray.
/// </summary>
public sealed class IdleMonitor : IDisposable
{
    private const long PreLockWarningMs = 10_000;
    private const long ForegroundWorkCapMs = 30 * 60_000;
    private const long ActiveSkipPollMs = 10_000;

    private const int SlowIntervalMs = 2000;
    private const int MediumIntervalMs = 1000;
    private const int FastIntervalMs = 250;

    private AppSettings _settings;
    private readonly ShowcaseController _controller;
    private readonly ActivityDetector _activity = new();
    private readonly PreLockPill _pill = new();
    private readonly System.Windows.Forms.Timer _timer;
    private readonly PowerModeChangedEventHandler _powerHandler;

    private long _lastBusyTick;
    private long _pausedUntilTick;
    private long _lastActivityPollTick;
    private ActivityReason _cachedReason;
    private string? _cachedDetail;

    public IdleMonitor(AppSettings settings, ShowcaseController controller)
    {
        _settings = settings;
        _controller = controller;
        _lastBusyTick = Environment.TickCount64;
        _timer = new System.Windows.Forms.Timer { Interval = SlowIntervalMs };
        _timer.Tick += (_, _) => Tick();
        _powerHandler = (_, e) =>
        {
            if (e.Mode == PowerModes.Resume)
                _lastBusyTick = Environment.TickCount64;
        };
        SystemEvents.PowerModeChanged += _powerHandler;
    }

    public void UpdateSettings(AppSettings settings)
    {
        _settings = settings;
        Tick();
    }

    public bool PausedByUser { get; set; }

    public bool IsTimedPauseActive => _pausedUntilTick > Environment.TickCount64;

    public void PauseFor(TimeSpan duration)
    {
        PausedByUser = false;
        _pausedUntilTick = Environment.TickCount64 + (long)duration.TotalMilliseconds;
        Tick();
    }

    public void ResumeAutoStart()
    {
        PausedByUser = false;
        _pausedUntilTick = 0;
        Tick();
    }

    public string StatusText { get; private set; } = "";

    public event Action? StatusChanged;

    public void Start()
    {
        Tick();
        _timer.Start();
    }

    public void HidePill() => _pill.Hide(immediate: true);

    public void Dispose()
    {
        try { SystemEvents.PowerModeChanged -= _powerHandler; } catch { }
        _timer.Stop();
        _timer.Dispose();
        _pill.Dispose();
    }

    private void SetInterval(int ms)
    {
        if (_timer.Interval != ms) _timer.Interval = ms;
    }

    private void SetStatus(string text)
    {
        if (text == StatusText) return;
        StatusText = text;
        StatusChanged?.Invoke();
    }

    private void Tick()
    {
        if (!_settings.HasPassword) { _pill.Hide(true); SetInterval(SlowIntervalMs); SetStatus("Set a password to turn on auto-start"); return; }
        if (_controller.IsActive) { _pill.Hide(true); SetInterval(SlowIntervalMs); SetStatus("Showcase is running"); return; }
        if (_controller.IsSessionLocked) { _pill.Hide(true); SetInterval(SlowIntervalMs); SetStatus("Windows is locked"); return; }
        if (!_settings.AutoLockEnabled) { _pill.Hide(); SetInterval(SlowIntervalMs); SetStatus("Auto-start is off"); return; }
        if (PausedByUser) { _pill.Hide(); SetInterval(SlowIntervalMs); SetStatus("Auto-start paused from the tray"); return; }

        long now = Environment.TickCount64;
        if (_pausedUntilTick > now)
        {
            _pill.Hide();
            SetInterval(SlowIntervalMs);
            int mins = Math.Max(1, (int)Math.Ceiling((_pausedUntilTick - now) / 60_000.0));
            SetStatus($"Paused for {mins} min");
            return;
        }
        _pausedUntilTick = 0;

        bool liveUiOpen = AppIpc.IsSettingsWindowOpen();
        var lii = new Native.LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<Native.LASTINPUTINFO>() };
        long sinceInput = Native.GetLastInputInfo(ref lii)
            ? unchecked((uint)Environment.TickCount - lii.dwTime)
            : 0;

        if (sinceInput < 1000 && _pill.IsVisible) _pill.Hide();

        if (sinceInput < ActiveSkipPollMs && !liveUiOpen)
        {
            _cachedReason = ActivityReason.None;
            _cachedDetail = null;
            _activity.ResetForegroundSample();
            SetInterval(SlowIntervalMs);
            SetStatus($"Auto-starts after {_settings.IdleMinutes} min idle");
            return;
        }

        long pollEvery = liveUiOpen ? 1000 : 1500;
        if (now - _lastActivityPollTick >= pollEvery)
        {
            _lastActivityPollTick = now;
            _cachedReason = _activity.Detect(_settings, out _cachedDetail);
        }

        var reason = _cachedReason;
        if (reason == ActivityReason.ForegroundWork && sinceInput >= ForegroundWorkCapMs)
            reason = ActivityReason.None;

        if (reason != ActivityReason.None)
        {
            _lastBusyTick = now;
            if (_pill.IsVisible) _pill.Hide();
            SetInterval(liveUiOpen ? MediumIntervalMs : SlowIntervalMs);
            SetStatus(reason switch
            {
                ActivityReason.Fullscreen => "Waiting · a full-screen app is open",
                ActivityReason.Media => "Waiting · a video or call is playing",
                ActivityReason.Audio => _cachedDetail is { } a ? $"Waiting · {a} is playing audio" : "Waiting · audio is playing",
                ActivityReason.ForegroundWork => _cachedDetail is { } w ? $"Waiting · {w} is working" : "Waiting · the active app is working",
                _ => "Waiting",
            });
            return;
        }

        long sinceEnd = now - _controller.LastEndedTick;
        long sinceBusy = now - _lastBusyTick;
        long effectiveIdleMs = Math.Min(sinceInput, Math.Min(sinceEnd, sinceBusy));
        long remainingMs = _settings.IdleMinutes * 60_000L - effectiveIdleMs;

        if (remainingMs <= 0)
        {
            _pill.Hide(true);
            SetInterval(SlowIntervalMs);
            SetStatus("Starting showcase…");
            _controller.Start();
            return;
        }

        if (remainingMs <= PreLockWarningMs + 2500)
            SetInterval(FastIntervalMs);
        else
            SetInterval(liveUiOpen ? MediumIntervalMs : SlowIntervalMs);

        if (liveUiOpen || remainingMs <= PreLockWarningMs + 5000)
        {
            var left = TimeSpan.FromMilliseconds(remainingMs + 999);
            SetStatus($"Starts in {(int)left.TotalMinutes}:{left.Seconds:00} if you stay away");
        }
        else
        {
            SetStatus($"Auto-starts after {_settings.IdleMinutes} min idle");
        }

        if (_settings.ShowPreLockCountdown && remainingMs <= PreLockWarningMs)
            _pill.Show(now + remainingMs, PreLockWarningMs);
        else if (_pill.IsVisible)
            _pill.Hide();
    }
}
