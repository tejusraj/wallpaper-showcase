using System;
using System.IO;
using System.Text;
using Microsoft.Win32;
using WallpaperShowcase.Interop;

namespace WallpaperShowcase.Core;

/// <summary>
/// Suppresses Windows toast notifications while Wallpaper Showcase is active so private messages
/// (WhatsApp, Discord, Mail, Teams) never pop up over your wallpaper.
/// Persists the exact original registry values to disk so they are restored cleanly even after a crash.
/// </summary>
public sealed class NotificationGuard
{
    private const string PushKey = @"Software\Microsoft\Windows\CurrentVersion\PushNotifications";
    private const string PushValue = "ToastEnabled";
    private const string GlobalKey = @"Software\Microsoft\Windows\CurrentVersion\Notifications\Settings";
    private const string GlobalValue = "NOC_GLOBAL_SETTING_TOASTS_ENABLED";

    private bool _active;
    private static string BackupPath => Path.Combine(AppSettings.Folder, "notifications.saved");

    public void Suppress()
    {
        if (_active) return;
        try
        {
            // Only record original state if a backup doesn't already exist from an unrecovered run.
            if (!File.Exists(BackupPath))
            {
                int? prevPush = ReadDword(PushKey, PushValue);
                int? prevGlobal = ReadDword(GlobalKey, GlobalValue);
                Directory.CreateDirectory(AppSettings.Folder);
                File.WriteAllText(BackupPath, $"{Serialize(prevPush)}|{Serialize(prevGlobal)}");
            }

            WriteDword(PushKey, PushValue, 0);
            WriteDword(GlobalKey, GlobalValue, 0);
            HideVisibleToastBanners();
            _active = true;
        }
        catch (Exception ex)
        {
            Logger.Write("Notification suppress failed: " + ex.Message);
        }
    }

    public void Restore()
    {
        if (!_active && !File.Exists(BackupPath)) return;
        _active = false;
        RestoreFromBackup();
    }

    public static void RecoverIfNeeded()
    {
        if (File.Exists(BackupPath)) RestoreFromBackup();
    }

    /// <summary>Hides any Windows notification banner already animating on screen.</summary>
    public static void HideVisibleToastBanners()
    {
        try
        {
            var cls = new StringBuilder(64);
            var title = new StringBuilder(64);
            Native.EnumWindows((h, _) =>
            {
                if (!Native.IsWindowVisible(h)) return true;
                cls.Clear();
                Native.GetClassName(h, cls, cls.Capacity);
                if (!string.Equals(cls.ToString(), "Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase))
                    return true;
                title.Clear();
                Native.GetWindowText(h, title, title.Capacity);
                if (title.ToString().Contains("notification", StringComparison.OrdinalIgnoreCase))
                    Native.ShowWindowAsync(h, Native.SW_HIDE);
                return true;
            }, IntPtr.Zero);
        }
        catch { }
    }

    private static void RestoreFromBackup()
    {
        try
        {
            if (File.Exists(BackupPath))
            {
                var parts = File.ReadAllText(BackupPath).Split('|');
                if (parts.Length >= 2)
                {
                    RestoreDword(PushKey, PushValue, Deserialize(parts[0]));
                    RestoreDword(GlobalKey, GlobalValue, Deserialize(parts[1]));
                }
            }
        }
        catch (Exception ex)
        {
            Logger.Write("Notification restore failed: " + ex.Message);
        }
        finally
        {
            try { File.Delete(BackupPath); } catch { }
        }
    }

    private static string Serialize(int? val) => val.HasValue ? val.Value.ToString() : "none";

    private static int? Deserialize(string s) => int.TryParse(s, out int v) ? v : null;

    private static int? ReadDword(string keyPath, string name)
    {
        using var k = Registry.CurrentUser.OpenSubKey(keyPath, writable: false);
        return k?.GetValue(name) is int v ? v : null;
    }

    private static void WriteDword(string keyPath, string name, int value)
    {
        using var k = Registry.CurrentUser.CreateSubKey(keyPath, writable: true);
        k?.SetValue(name, value, RegistryValueKind.DWord);
    }

    private static void RestoreDword(string keyPath, string name, int? original)
    {
        if (original.HasValue)
        {
            WriteDword(keyPath, name, original.Value);
        }
        else
        {
            using var k = Registry.CurrentUser.OpenSubKey(keyPath, writable: true);
            k?.DeleteValue(name, throwOnMissingValue: false);
        }
    }
}
