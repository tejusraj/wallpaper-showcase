using System;
using System.Threading;
using System.Windows;
using System.Windows.Interop;
using WallpaperShowcase.Core;
using WallpaperShowcase.UI;

namespace WallpaperShowcase;

/// <summary>
/// On-demand WPF Settings process (`--settings`). Exits completely when the user clicks
/// "Close to tray", releasing 100% of WPF &amp; Fluent UI memory back to Windows.
/// </summary>
public partial class App : Application
{
    // Hardware GPU acceleration is enabled for this short-lived `--settings` process
    // for 60-144 Hz smooth scrolling & animations; exiting releases 100% of WPF/GPU memory
    // while the separate zero-WPF tray daemon stays at ~4 MB RAM.
    private Mutex? _uiMutex;
    private EventWaitHandle? _activateEv;
    private EventWaitHandle? _closeEv;
    private RegisteredWaitHandle? _activateReg;
    private RegisteredWaitHandle? _closeReg;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _uiMutex = new Mutex(true, AppIpc.SettingsMutexName, out bool first);
        if (!first)
        {
            AppIpc.Signal(AppIpc.ActivateSettingsEvent);
            Shutdown();
            return;
        }

        DispatcherUnhandledException += (_, ex) =>
        {
            Logger.Write("Settings UI exception: " + ex.Exception);
            MessageBox.Show("Unexpected error:\n\n" + ex.Exception.Message, "Wallpaper Showcase",
                MessageBoxButton.OK, MessageBoxImage.Error);
            ex.Handled = true;
        };

        var win = new SettingsWindow();
        MainWindow = win;

        _activateEv = new EventWaitHandle(false, EventResetMode.AutoReset, AppIpc.ActivateSettingsEvent);
        _closeEv = new EventWaitHandle(false, EventResetMode.AutoReset, AppIpc.CloseSettingsEvent);

        _activateReg = ThreadPool.RegisterWaitForSingleObject(_activateEv, (_, _) => Dispatcher.BeginInvoke(() =>
        {
            if (win.WindowState == WindowState.Minimized) win.WindowState = WindowState.Normal;
            var hwnd = new WindowInteropHelper(win).Handle;
            if (hwnd != IntPtr.Zero) WindowsHello.ForceForeground(hwnd);
            win.Activate();
        }), null, Timeout.Infinite, false);

        _closeReg = ThreadPool.RegisterWaitForSingleObject(_closeEv, (_, _) => Dispatcher.BeginInvoke(() =>
        {
            try { win.Close(); } catch { }
        }), null, Timeout.Infinite, false);

        win.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try { _activateReg?.Unregister(null); } catch { }
        try { _closeReg?.Unregister(null); } catch { }
        try { _activateEv?.Dispose(); } catch { }
        try { _closeEv?.Dispose(); } catch { }
        try { _uiMutex?.Dispose(); } catch { }
        base.OnExit(e);
    }
}
