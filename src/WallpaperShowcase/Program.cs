using System;
using System.Linq;
using System.Runtime.CompilerServices;
using WallpaperShowcase.Core;

namespace WallpaperShowcase;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Any(a => string.Equals(a, "--quit", StringComparison.OrdinalIgnoreCase)))
        {
            AppIpc.Signal(AppIpc.CloseSettingsEvent);
            AppIpc.Signal(AppIpc.QuitDaemonEvent);
            return;
        }

        bool settingsMode = args.Any(a => string.Equals(a, "--settings", StringComparison.OrdinalIgnoreCase));
        if (settingsMode)
        {
            RunSettingsUi();
            return;
        }

        bool trayOnly = args.Any(a => string.Equals(a, "--tray", StringComparison.OrdinalIgnoreCase));
        DaemonApp.Run(trayOnly);
    }

    // NoInlining guarantees WPF assemblies (PresentationCore, PresentationFramework, wpfgfx)
    // are NEVER loaded or JIT-compiled when running as the background tray daemon.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunSettingsUi()
    {
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
