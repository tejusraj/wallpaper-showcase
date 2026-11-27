using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using WallpaperShowcase.Interop;

namespace WallpaperShowcase.Core;

/// <summary>Finds Windows settings that would hide or interrupt the wallpaper.</summary>
public static class PowerCheck
{
    private static readonly Guid SubVideo = new("7516b95f-f776-4464-8c53-06167f40cc99");
    private static readonly Guid VideoIdle = new("3c0bc021-c8a8-4e07-a973-6b14cbcb2b7e");
    private static readonly Guid SubSleep = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    private static readonly Guid StandbyIdle = new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");
    private static readonly Guid HibernateIdle = new("9d7815a6-7ee4-497e-8888-515a05f02364");

    public static (bool Checked, List<string> Warnings) RunDiagnostic(int idleMinutes)
    {
        var warnings = new List<string>();
        int idleSeconds = idleMinutes * 60;
        bool schemeChecked = false;

        try
        {
            if (Native.PowerGetActiveScheme(IntPtr.Zero, out var ptr) == 0)
            {
                schemeChecked = true;
                var scheme = Marshal.PtrToStructure<Guid>(ptr);
                Native.LocalFree(ptr);
                Check(warnings, scheme, SubVideo, VideoIdle, "Screen turns off", idleSeconds);
                Check(warnings, scheme, SubSleep, StandbyIdle, "Laptop goes to sleep", idleSeconds);
                Check(warnings, scheme, SubSleep, HibernateIdle, "Laptop hibernates", idleSeconds);
            }
        }
        catch { }

        try
        {
            using var desk = Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop");
            var active = desk?.GetValue("ScreenSaveActive") as string;
            var exe = desk?.GetValue("SCRNSAVE.EXE") as string;
            if (active == "1" && !string.IsNullOrWhiteSpace(exe))
                warnings.Add("A screen saver is enabled. It will cover your wallpaper. Turn it off in Settings › Personalization › Lock screen › Screen saver.");
        }
        catch { }

        try
        {
            using var sys = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System");
            if (sys?.GetValue("InactivityTimeoutSecs") is int secs && secs > 0)
                warnings.Add($"A security policy locks Windows after {Format(secs)} of inactivity. It will replace the showcase with the lock screen.");
        }
        catch { }

        try
        {
            using var wl = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows NT\CurrentVersion\Winlogon");
            if (wl?.GetValue("EnableGoodbye") is int g && g == 1)
                warnings.Add("Dynamic lock is on. Windows locks when your paired phone goes out of range (Settings › Accounts › Sign-in options).");
        }
        catch { }

        return (schemeChecked, warnings);
    }

    private static void Check(List<string> warnings, Guid scheme, Guid sub, Guid setting, string what, int idleSeconds)
    {
        if (Native.PowerReadACValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint ac) == 0 && ac != 0 && ac <= idleSeconds)
            warnings.Add($"{what} after {Format((int)ac)} when plugged in, before the showcase can start. Set it to Never or longer than your auto-lock time.");
        if (Native.PowerReadDCValueIndex(IntPtr.Zero, ref scheme, ref sub, ref setting, out uint dc) == 0 && dc != 0 && dc <= idleSeconds)
            warnings.Add($"{what} after {Format((int)dc)} on battery, before the showcase can start. Set it to Never or longer than your auto-lock time.");
    }

    private static string Format(int seconds)
    {
        if (seconds < 60) return $"{seconds} s";
        int m = seconds / 60;
        return m == 1 ? "1 minute" : $"{m} minutes";
    }
}
