using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using WallpaperShowcase.Interop;

namespace WallpaperShowcase.Core;

public enum ActivityReason
{
    None,
    Fullscreen,
    Media,
    Audio,
    ForegroundWork,
}

/// <summary>
/// Low-allocation detector for passive user engagement:
/// full-screen apps, videos/calls holding a display power request, non-wallpaper audio,
/// and a focused app that is visibly working (e.g. an AI agent or build).
/// Uses direct Win32 handles instead of managed Process snapshots to keep RAM/GC flat.
/// </summary>
public sealed class ActivityDetector
{
    private const double ForegroundCorePercent = 8.0;
    private const int ForegroundStreakNeeded = 3;

    private static readonly HashSet<string> WallpaperProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "wallpaper32", "wallpaper64", "webwallpaper32", "wallpaper64_c", "Lively", "Livelywpf", "LivelySubProcess",
    };

    private static readonly HashSet<string> ShellClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd",
    };

    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private readonly Dictionary<string, string> _friendlyNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly StringBuilder _clsBuf = new(128);
    private readonly StringBuilder _pathBuf = new(512);

    private string? _lastFgExeName;
    private long _lastFgCpuTicks;
    private long _lastFgSampleTick;
    private int _fgBusyStreak;

    public void ResetForegroundSample()
    {
        _lastFgExeName = null;
        _lastFgSampleTick = 0;
        _fgBusyStreak = 0;
    }

    public ActivityReason Detect(AppSettings settings, out string? detail)
    {
        detail = null;

        if (settings.SkipWhenFullscreen && IsFullscreenOrPresenting())
            return ActivityReason.Fullscreen;

        if (settings.SkipWhenVideoOrBusy && IsDisplayPowerRequested())
            return ActivityReason.Media;

        if (settings.SkipWhenAudioPlaying && IsNonWallpaperAudioPlaying(out var audioApp))
        {
            detail = audioApp;
            return ActivityReason.Audio;
        }

        if (settings.SkipWhenVideoOrBusy && IsForegroundAppActivelyWorking(out var fgName))
        {
            detail = fgName;
            return ActivityReason.ForegroundWork;
        }

        return ActivityReason.None;
    }

    private static bool IsFullscreenOrPresenting()
    {
        return Native.SHQueryUserNotificationState(out int state) == 0 && state is 2 or 3 or 4;
    }

    private static bool IsDisplayPowerRequested()
    {
        if (Native.CallNtPowerInformation(Native.SystemExecutionState, IntPtr.Zero, 0, out uint state, sizeof(uint)) != 0)
            return false;
        return (state & Native.ES_DISPLAY_REQUIRED) != 0;
    }

    private bool TryGetProcessImage(uint pid, out string fullPath, out string procName)
    {
        fullPath = "";
        procName = "";
        IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return false;
        try
        {
            _pathBuf.Clear();
            uint cap = (uint)_pathBuf.Capacity;
            if (!Native.QueryFullProcessImageName(h, 0, _pathBuf, ref cap) || cap == 0) return false;
            fullPath = _pathBuf.ToString();
            procName = Path.GetFileNameWithoutExtension(fullPath);
            return procName.Length > 0;
        }
        finally
        {
            Native.CloseHandle(h);
        }
    }

    private static long GetProcessCpuTicks(uint pid)
    {
        IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return 0;
        try
        {
            return Native.GetProcessTimes(h, out _, out _, out long kernel, out long user) ? kernel + user : 0;
        }
        finally
        {
            Native.CloseHandle(h);
        }
    }

    private static long SumGroupCpuTicks(string exeFileName)
    {
        long total = 0;
        IntPtr snap = Native.CreateToolhelp32Snapshot(Native.TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return 0;
        try
        {
            var entry = new Native.PROCESSENTRY32W { dwSize = (uint)Marshal.SizeOf<Native.PROCESSENTRY32W>() };
            if (Native.Process32FirstW(snap, ref entry))
            {
                do
                {
                    if (string.Equals(entry.szExeFile, exeFileName, StringComparison.OrdinalIgnoreCase))
                        total += GetProcessCpuTicks(entry.th32ProcessID);
                }
                while (Native.Process32NextW(snap, ref entry));
            }
        }
        finally
        {
            Native.CloseHandle(snap);
        }
        return total;
    }

    private string Friendly(string procName, string fullPath)
    {
        if (_friendlyNames.TryGetValue(procName, out var cached)) return cached;
        string name = procName;
        try
        {
            if (fullPath.Length > 0)
            {
                var desc = FileVersionInfo.GetVersionInfo(fullPath).FileDescription;
                if (!string.IsNullOrWhiteSpace(desc)) name = desc.Trim();
            }
        }
        catch { }
        if (name == procName && name.Length > 0) name = char.ToUpperInvariant(name[0]) + name[1..];
        if (_friendlyNames.Count > 64) _friendlyNames.Clear();
        _friendlyNames[procName] = name;
        return name;
    }

    private bool IsForegroundAppActivelyWorking(out string? appName)
    {
        appName = null;
        try
        {
            var fg = Native.GetForegroundWindow();
            if (fg == IntPtr.Zero || Native.IsIconic(fg)) { _fgBusyStreak = 0; return false; }

            _clsBuf.Clear();
            Native.GetClassName(fg, _clsBuf, _clsBuf.Capacity);
            if (ShellClasses.Contains(_clsBuf.ToString())) { _fgBusyStreak = 0; return false; }

            Native.GetWindowThreadProcessId(fg, out uint pid);
            if (pid == 0 || pid == _ownPid) { _fgBusyStreak = 0; return false; }

            if (!TryGetProcessImage(pid, out string fullPath, out string procName))
            {
                _fgBusyStreak = 0;
                return false;
            }

            if (WallpaperProcesses.Contains(procName) || string.Equals(procName, "explorer", StringComparison.OrdinalIgnoreCase))
            {
                _fgBusyStreak = 0;
                return false;
            }

            string exeName = Path.GetFileName(fullPath);
            long totalCpuTicks = SumGroupCpuTicks(exeName);

            long now = Environment.TickCount64;
            if (!string.Equals(exeName, _lastFgExeName, StringComparison.OrdinalIgnoreCase) || _lastFgSampleTick == 0)
            {
                _lastFgExeName = exeName;
                _lastFgCpuTicks = totalCpuTicks;
                _lastFgSampleTick = now;
                _fgBusyStreak = 0;
                return false;
            }

            long wallMs = now - _lastFgSampleTick;
            if (wallMs >= 800)
            {
                // FILETIME ticks are 100-nanosecond intervals (10,000 ticks = 1 ms).
                double cpuMs = (totalCpuTicks - _lastFgCpuTicks) / 10_000.0;
                _lastFgCpuTicks = totalCpuTicks;
                _lastFgSampleTick = now;

                double singleCorePercent = cpuMs / wallMs * 100.0;
                _fgBusyStreak = singleCorePercent >= ForegroundCorePercent
                    ? Math.Min(_fgBusyStreak + 1, ForegroundStreakNeeded + 2)
                    : Math.Max(_fgBusyStreak - 1, 0);
            }

            if (_fgBusyStreak >= ForegroundStreakNeeded)
            {
                appName = Friendly(procName, fullPath);
                return true;
            }
            return false;
        }
        catch
        {
            return false;
        }
    }

    private bool IsNonWallpaperAudioPlaying(out string? appName)
    {
        appName = null;
        IMMDeviceEnumerator? enumerator = null;
        IMMDevice? device = null;
        IAudioSessionManager2? manager = null;
        IAudioSessionEnumerator? sessions = null;
        try
        {
            var type = Type.GetTypeFromCLSID(new Guid("BCDE0395-E52F-467C-8E3D-C4579291692E"));
            if (type == null) return false;
            enumerator = (IMMDeviceEnumerator?)Activator.CreateInstance(type);
            if (enumerator == null) return false;

            if (enumerator.GetDefaultAudioEndpoint(0, 1, out device) != 0 || device == null) return false;

            var iidMgr = typeof(IAudioSessionManager2).GUID;
            if (device.Activate(ref iidMgr, 0x17, IntPtr.Zero, out var mgrObj) != 0 || mgrObj is not IAudioSessionManager2 m)
                return false;
            manager = m;

            if (manager.GetSessionEnumerator(out sessions) != 0 || sessions == null) return false;
            if (sessions.GetCount(out int count) != 0) return false;

            for (int i = 0; i < count; i++)
            {
                if (sessions.GetSession(i, out var ctrl) != 0 || ctrl == null) continue;
                try
                {
                    if (ctrl.GetState(out int state) != 0 || state != 1) continue;
                    if (ctrl is not IAudioSessionControl2 ctrl2) continue;
                    ctrl2.GetProcessId(out uint pid);
                    if (pid == 0 || pid == _ownPid) continue;

                    string fullPath = "", procName = "";
                    if (TryGetProcessImage(pid, out fullPath, out procName) && WallpaperProcesses.Contains(procName))
                        continue;

                    if (ctrl is IAudioMeterInformation meter && meter.GetPeakValue(out float peak) == 0 && peak > 0.008f)
                    {
                        appName = procName.Length > 0 ? Friendly(procName, fullPath) : null;
                        return true;
                    }
                }
                finally
                {
                    Marshal.ReleaseComObject(ctrl);
                }
            }
            return false;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (sessions != null) Marshal.ReleaseComObject(sessions);
            if (manager != null) Marshal.ReleaseComObject(manager);
            if (device != null) Marshal.ReleaseComObject(device);
            if (enumerator != null) Marshal.ReleaseComObject(enumerator);
        }
    }

    // ---- Minimal WASAPI COM interop ----------------------------------------

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IntPtr ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice? ppEndpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint dwClsCtx, IntPtr pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object? ppInterface);
    }

    [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionManager2
    {
        [PreserveSig] int GetAudioSessionControl(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr SessionControl);
        [PreserveSig] int GetSimpleAudioVolume(IntPtr AudioSessionGuid, uint StreamFlags, out IntPtr AudioVolume);
        [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator? SessionEnum);
    }

    [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionEnumerator
    {
        [PreserveSig] int GetCount(out int SessionCount);
        [PreserveSig] int GetSession(int SessionCount, out IAudioSessionControl? Session);
    }

    [ComImport, Guid("F4B1A599-7266-4319-A8CA-E70ACB11E8CD"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl
    {
        [PreserveSig] int GetState(out int pRetVal);
    }

    [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioSessionControl2
    {
        [PreserveSig] int GetState(out int pRetVal);
        [PreserveSig] int GetDisplayName([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetDisplayName([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetIconPath([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int SetIconPath([MarshalAs(UnmanagedType.LPWStr)] string Value, ref Guid EventContext);
        [PreserveSig] int GetGroupingParam(out Guid pRetVal);
        [PreserveSig] int SetGroupingParam(ref Guid Override, ref Guid EventContext);
        [PreserveSig] int RegisterAudioSessionNotification(IntPtr NewNotifications);
        [PreserveSig] int UnregisterAudioSessionNotification(IntPtr NewNotifications);
        [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string pRetVal);
        [PreserveSig] int GetProcessId(out uint pRetVal);
    }

    [ComImport, Guid("C02216F6-8C67-4B5B-9D00-D008E73E0064"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioMeterInformation
    {
        [PreserveSig] int GetPeakValue(out float pfPeak);
    }
}
