using System;
using Microsoft.Win32;

namespace WallpaperShowcase.Core;

/// <summary>
/// Manages Start-with-Windows via HKCU\Software\Microsoft\Windows\CurrentVersion\Run
/// so Wallpaper Showcase starts quietly in the system tray at sign-in with no UAC prompt.
/// </summary>
public static class StartupManager
{
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "WallpaperShowcase";

    public static bool IsEnabled()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
            return key?.GetValue(ValueName) is string s && !string.IsNullOrWhiteSpace(s);
        }
        catch
        {
            return false;
        }
    }

    public static void Enable()
    {
        var exe = Environment.ProcessPath ?? throw new InvalidOperationException("Unknown executable path.");
        using var key = Registry.CurrentUser.CreateSubKey(RunKeyPath, writable: true)
            ?? throw new InvalidOperationException("Unable to open startup registry key.");
        key.SetValue(ValueName, $"\"{exe}\" --tray", RegistryValueKind.String);
    }

    public static void Disable()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        key?.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    /// <summary>Keeps the startup entry pointing at this exe if it was moved.</summary>
    public static void RefreshIfEnabled()
    {
        try { if (IsEnabled()) Enable(); } catch (Exception ex) { Logger.Write("Startup refresh: " + ex.Message); }
    }
}
