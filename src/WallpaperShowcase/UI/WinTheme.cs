using System;
using System.Drawing;
using Microsoft.Win32;
using WallpaperShowcase.Interop;

namespace WallpaperShowcase.UI;

/// <summary>Reads the Windows 11 accent colour, light/dark mode, and applies native DWM window chrome (zero WPF dependency).</summary>
public static class WinTheme
{
    public static Color Accent
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
                if (k?.GetValue("AccentColor") is int v)
                {
                    uint u = unchecked((uint)v); // 0xAABBGGRR
                    return Color.FromArgb(255, (int)(u & 0xFF), (int)((u >> 8) & 0xFF), (int)((u >> 16) & 0xFF));
                }
            }
            catch { }
            return Color.FromArgb(255, 0x00, 0x78, 0xD4);
        }
    }

    /// <summary>True when the Windows shell (taskbar, notifications) uses dark mode.</summary>
    public static bool ShellIsDark
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                if (k?.GetValue("SystemUsesLightTheme") is int v) return v == 0;
            }
            catch { }
            return true;
        }
    }

    /// <summary>True when Windows apps use dark mode.</summary>
    public static bool AppsAreDark
    {
        get
        {
            try
            {
                using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
                if (k?.GetValue("AppsUseLightTheme") is int v) return v == 0;
            }
            catch { }
            return true;
        }
    }

    /// <summary>Applies Windows 11 immersive dark/light titlebar and native DWM rounded corners to any HWND.</summary>
    public static void ApplyWindowChrome(IntPtr hwnd, bool useShellDark = false)
    {
        if (hwnd == IntPtr.Zero) return;
        try
        {
            int dark = (useShellDark ? ShellIsDark : AppsAreDark) ? 1 : 0;
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_USE_IMMERSIVE_DARK_MODE, ref dark, sizeof(int));
            int round = Native.DWMWCP_ROUND;
            Native.DwmSetWindowAttribute(hwnd, Native.DWMWA_WINDOW_CORNER_PREFERENCE, ref round, sizeof(int));
        }
        catch { }
    }

    /// <summary>Lightens (amount &gt; 0) or darkens (amount &lt; 0) a colour.</summary>
    public static Color Shade(Color c, double amount)
    {
        int Mix(byte ch) => amount >= 0
            ? (int)(ch + (255 - ch) * amount)
            : (int)(ch * (1 + amount));
        return Color.FromArgb(c.A, Math.Clamp(Mix(c.R), 0, 255), Math.Clamp(Mix(c.G), 0, 255), Math.Clamp(Mix(c.B), 0, 255));
    }
}
