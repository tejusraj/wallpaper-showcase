using System;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using WallpaperShowcase.UI;

namespace WallpaperShowcase.Core;

/// <summary>
/// Ultra-lightweight, zero-WPF background tray and lock daemon.
/// Launches the WPF Settings window only on demand as a short-lived child process (`--settings`)
/// so closing Settings immediately releases 100% of WPF memory back to Windows.
/// </summary>
public sealed class DaemonApp : ApplicationContext
{
    private readonly SynchronizationContext _ui;
    private readonly AppIpc.StatusPublisher _statusPub;
    private readonly EventWaitHandle _openEv;
    private readonly EventWaitHandle _reloadEv;
    private readonly EventWaitHandle _suspendHotkeysEv;
    private readonly EventWaitHandle _suspendedAckEv;
    private readonly EventWaitHandle _resumeHotkeysEv;
    private readonly EventWaitHandle _startEv;
    private readonly EventWaitHandle _quitEv;
    private readonly RegisteredWaitHandle _openReg;
    private readonly RegisteredWaitHandle _reloadReg;
    private readonly RegisteredWaitHandle _suspendHotkeysReg;
    private readonly RegisteredWaitHandle _resumeHotkeysReg;
    private readonly RegisteredWaitHandle _startReg;
    private readonly RegisteredWaitHandle _quitReg;
    private bool _hotkeysSuspended;
    private readonly HotkeyHost _hotkeys;
    private readonly TrayIcon _tray;

    private Process? _settingsProc;
    private bool _trayHintShown;
    private bool _startingSoon;
    private bool _pendingSettingsReload;
    private string? _notifiedUpdateTag;
    private readonly System.Windows.Forms.Timer _updateTimer;
    private readonly System.Windows.Forms.Timer _trimTimer;

    public AppSettings Settings { get; private set; }
    public ShowcaseController Controller { get; }
    public IdleMonitor Idle { get; }
    public IntPtr MessageWindowHandle => _hotkeys.Handle;

    public static void Run(bool trayOnly)
    {
        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        using var mutex = new Mutex(true, AppIpc.DaemonMutexName, out bool firstInstance);
        if (!firstInstance)
        {
            if (!trayOnly) AppIpc.Signal(AppIpc.OpenSettingsEvent);
            return;
        }

        DesktopStage.RecoverIfNeeded();
        NotificationGuard.RecoverIfNeeded();

        using var app = new DaemonApp(trayOnly);
        AppDomain.CurrentDomain.UnhandledException += (_, a) =>
        {
            Logger.Write("Fatal: " + a.ExceptionObject);
            app.Controller.EmergencyStop();
        };
        Application.ThreadException += (_, a) =>
        {
            Logger.Write("Daemon exception: " + a.Exception);
            if (app.Controller.IsActive) app.Controller.EmergencyStop();
        };

        Application.Run(app);
    }

    private DaemonApp(bool trayOnly)
    {
        SynchronizationContext.SetSynchronizationContext(new WindowsFormsSynchronizationContext());
        _ui = SynchronizationContext.Current!;

        Settings = AppSettings.Load();
        _statusPub = new AppIpc.StatusPublisher();

        Controller = new ShowcaseController(Settings, _ui, () => ScheduleMemoryTrim(500));
        Controller.StateChanged += (_, _) =>
        {
            if (!Controller.IsActive && _pendingSettingsReload)
            {
                _pendingSettingsReload = false;
                ReloadSettings();
            }
            _tray?.Refresh();
        };

        Idle = new IdleMonitor(Settings, Controller);
        Idle.StatusChanged += () =>
        {
            _statusPub.Publish(Idle.StatusText);
            _tray?.Refresh();
        };

        _hotkeys = new HotkeyHost();
        _hotkeys.Pressed += StartShowcaseSoon;
        ApplyShowcaseHotkey();

        _tray = new TrayIcon(this);

        _openEv = new EventWaitHandle(false, EventResetMode.AutoReset, AppIpc.OpenSettingsEvent);
        _reloadEv = new EventWaitHandle(false, EventResetMode.AutoReset, AppIpc.ReloadSettingsEvent);
        _suspendHotkeysEv = new EventWaitHandle(false, EventResetMode.AutoReset, AppIpc.SuspendHotkeysEvent);
        _suspendedAckEv = new EventWaitHandle(false, EventResetMode.ManualReset, AppIpc.HotkeysSuspendedAckEvent);
        _resumeHotkeysEv = new EventWaitHandle(false, EventResetMode.AutoReset, AppIpc.ResumeHotkeysEvent);
        _startEv = new EventWaitHandle(false, EventResetMode.AutoReset, AppIpc.StartNowEvent);
        _quitEv = new EventWaitHandle(false, EventResetMode.AutoReset, AppIpc.QuitDaemonEvent);

        _openReg = ThreadPool.RegisterWaitForSingleObject(_openEv, (_, _) => _ui.Post(_ => OpenSettings(), null), null, Timeout.Infinite, false);
        _reloadReg = ThreadPool.RegisterWaitForSingleObject(_reloadEv, (_, _) => _ui.Post(_ => ReloadSettings(), null), null, Timeout.Infinite, false);
        _suspendHotkeysReg = ThreadPool.RegisterWaitForSingleObject(_suspendHotkeysEv, (_, _) => _ui.Post(_ => SuspendHotkeys(), null), null, Timeout.Infinite, false);
        _resumeHotkeysReg = ThreadPool.RegisterWaitForSingleObject(_resumeHotkeysEv, (_, _) => _ui.Post(_ => ResumeHotkeys(), null), null, Timeout.Infinite, false);
        _startReg = ThreadPool.RegisterWaitForSingleObject(_startEv, (_, _) => _ui.Post(_ => StartShowcaseSoon(), null), null, Timeout.Infinite, false);
        _quitReg = ThreadPool.RegisterWaitForSingleObject(_quitEv, (_, _) => _ui.Post(_ => ExitApp(), null), null, Timeout.Infinite, false);

        Idle.Start();
        _statusPub.Publish(Idle.StatusText);

        if (!trayOnly || !Settings.HasPassword)
            OpenSettings();

        Task.Run(async () =>
        {
            StartupManager.RefreshIfEnabled();
            AppSettings.WarmUpCrypto();
            await WindowsHello.WarmUpAsync().ConfigureAwait(false);
        });

        _trimTimer = new System.Windows.Forms.Timer { Interval = 1500 };
        _trimTimer.Tick += (_, _) =>
        {
            _trimTimer.Stop();
            if (!Controller.IsActive) MemoryTrimmer.Trim();
        };
        ScheduleMemoryTrim(1500);

        // Quietly check GitHub for updates 45s after launch, then once every 24 hours.
        _updateTimer = new System.Windows.Forms.Timer { Interval = 45_000 };
        _updateTimer.Tick += (_, _) =>
        {
            _updateTimer.Interval = 24 * 60 * 60 * 1000;
            _ = CheckForUpdatesQuietlyAsync();
        };
        _updateTimer.Start();

        Logger.Write("App started");
    }

    private async Task CheckForUpdatesQuietlyAsync()
    {
        if (Controller.IsActive) return;
        var info = await UpdateChecker.CheckAsync();
        if (info != null && info.Tag != _notifiedUpdateTag)
        {
            _notifiedUpdateTag = info.Tag;
            _ui.Post(_ =>
            {
                if (!Controller.IsActive)
                    _tray.ShowHint($"Wallpaper Showcase {info.Tag} is available",
                        "Open Settings and click Update now to upgrade automatically.");
            }, null);
        }
        _ui.Post(_ => ScheduleMemoryTrim(1500), null);
    }

    public void OpenSettings()
    {
        if (Controller.IsActive) return;

        // If our own Settings UI process is already open, signal it directly by IPC (never FindWindow by title).
        if (AppIpc.IsSettingsWindowOpen())
        {
            AppIpc.Signal(AppIpc.ActivateSettingsEvent);
            return;
        }

        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            var p = Process.Start(new ProcessStartInfo(exe, "--settings") { UseShellExecute = false });
            if (p != null)
            {
                _settingsProc?.Dispose();
                _settingsProc = p;
                p.EnableRaisingEvents = true;
                p.Exited += (_, _) => _ui.Post(_ => OnSettingsClosed(), null);
            }
        }
        catch (Exception ex)
        {
            Logger.Write("OpenSettings failed: " + ex.Message);
        }
    }

    private void OnSettingsClosed()
    {
        // Crash-safe guarantee: always restore global hotkeys whenever Settings exits.
        if (_hotkeysSuspended) ResumeHotkeys();

        if (!_trayHintShown && !Controller.IsActive)
        {
            _trayHintShown = true;
            _tray.ShowHint("Wallpaper Showcase is running quietly",
                "It watches for idle time from the system tray using minimal RAM. Right-click the icon for quick options.");
        }
        ScheduleMemoryTrim(400);
    }

    private void SuspendHotkeys()
    {
        _hotkeysSuspended = true;
        _hotkeys.Unregister();
        try { _suspendedAckEv.Set(); } catch { }
    }

    private void ResumeHotkeys()
    {
        _hotkeysSuspended = false;
        ApplyShowcaseHotkey();
    }

    private void ReloadSettings()
    {
        // Security: never allow hot-swapping settings.json while the PC is locked.
        if (Controller.IsActive)
        {
            _pendingSettingsReload = true;
            return;
        }
        Settings = AppSettings.Load();
        Controller.UpdateSettings(Settings);
        Idle.UpdateSettings(Settings);
        if (!_hotkeysSuspended) ApplyShowcaseHotkey();
        _tray.Refresh();
    }

    public bool ApplyShowcaseHotkey() => _hotkeys.Register(Settings.ShowcaseHotkey);

    public void StartShowcaseSoon()
    {
        if (Controller.IsActive || _startingSoon) return;
        if (!Settings.HasPassword)
        {
            OpenSettings();
            return;
        }

        _startingSoon = true;
        _trayHintShown = true;
        Idle.HidePill();

        bool settingsOpen = AppIpc.IsSettingsWindowOpen();
        if (!settingsOpen)
        {
            _startingSoon = false;
            Controller.Start();
            return;
        }

        // Signal our own Settings UI process to close cleanly, then begin the fade as soon as it closes
        // (polls every 15 ms up to 135 ms instead of sleeping a flat delay).
        AppIpc.Signal(AppIpc.CloseSettingsEvent);

        int waited = 0;
        var t = new System.Windows.Forms.Timer { Interval = 15 };
        t.Tick += (_, _) =>
        {
            waited += 15;
            if (AppIpc.IsSettingsWindowOpen() && waited < 135) return;
            t.Stop();
            t.Dispose();
            _startingSoon = false;
            Controller.Start();
        };
        t.Start();
    }

    public void ScheduleMemoryTrim(int delayMs = 400)
    {
        _trimTimer.Stop();
        _trimTimer.Interval = Math.Max(50, delayMs);
        _trimTimer.Start();
    }

    public void ExitApp()
    {
        // Security: if an external --quit signal arrives while locked, lock Windows first
        // so the desktop can never be exposed without authenticating.
        if (Controller.IsActive && !Controller.IsSessionLocked)
        {
            Logger.Write("Quit requested while locked: locking Windows first");
            Interop.Native.LockWorkStation();
        }
        AppIpc.Signal(AppIpc.CloseSettingsEvent);
        Controller.EmergencyStop();
        ExitThread();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            try { _openReg.Unregister(null); } catch { }
            try { _reloadReg.Unregister(null); } catch { }
            try { _suspendHotkeysReg.Unregister(null); } catch { }
            try { _resumeHotkeysReg.Unregister(null); } catch { }
            try { _startReg.Unregister(null); } catch { }
            try { _quitReg.Unregister(null); } catch { }
            try { _openEv.Dispose(); } catch { }
            try { _reloadEv.Dispose(); } catch { }
            try { _suspendHotkeysEv.Dispose(); } catch { }
            try { _suspendedAckEv.Dispose(); } catch { }
            try { _resumeHotkeysEv.Dispose(); } catch { }
            try { _startEv.Dispose(); } catch { }
            try { _quitEv.Dispose(); } catch { }
            try { _settingsProc?.Dispose(); } catch { }
            try { _updateTimer.Stop(); _updateTimer.Dispose(); } catch { }
            try { _trimTimer.Stop(); _trimTimer.Dispose(); } catch { }
            try { Idle.Dispose(); } catch { }
            try { Controller.EmergencyStop(); } catch { }
            try { _hotkeys.Dispose(); } catch { }
            try { _tray.Dispose(); } catch { }
            try { _statusPub.Dispose(); } catch { }
        }
        base.Dispose(disposing);
    }
}
