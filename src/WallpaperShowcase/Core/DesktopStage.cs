using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using WallpaperShowcase.Interop;

namespace WallpaperShowcase.Core;

/// <summary>
/// Clears the stage so only the wallpaper is visible: minimizes app windows,
/// hides desktop icons, the taskbar(s) and the mouse cursor - and puts it all back afterwards.
/// </summary>
public sealed class DesktopStage
{
    private static readonly uint[] CursorIds =
    {
        32512, 32513, 32514, 32515, 32516, 32640, 32641, 32642, 32643, 32644, 32645, 32646,
        32648, 32649, 32650, 32651, 32671, 32672,
    };

    private static readonly byte[] BlankCursorAnd = CreateFilled(32 * 32 / 8, 0xFF);
    private static readonly byte[] BlankCursorXor = new byte[32 * 32 / 8];

    private static byte[] CreateFilled(int len, byte val)
    {
        var arr = new byte[len];
        Array.Fill(arr, val);
        return arr;
    }

    private static readonly HashSet<string> IgnoredClasses = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
        "Credential Dialog Xaml Host", "NotifyIconOverflowWindow", "TopLevelWindowForOverflowXamlIsland",
        "XamlExplorerHostIslandWindow", "ForegroundStaging", "MultitaskingViewFrame", "TaskListThumbnailWnd",
        "EdgeUiInputTopWndClass", "Shell_InputSwitchTopLevelWindow", "ApplicationManager_ImmersiveShellWindow",
    };

    // Wallpaper engines that may host their render window at top level - never touch them.
    private static readonly HashSet<string> IgnoredProcesses = new(StringComparer.OrdinalIgnoreCase)
    {
        "wallpaper32", "wallpaper64", "webwallpaper32", "Lively", "Livelywpf", "CredentialUIBroker", "LockApp",
    };

    private readonly List<IntPtr> _minimized = new();
    private readonly HashSet<IntPtr> _minimizedSet = new();
    private readonly Dictionary<uint, bool> _pidIgnored = new();
    private readonly StringBuilder _pathBuf = new(512);
    private readonly uint _ownPid = (uint)Environment.ProcessId;
    private IntPtr _previousForeground;
    private IntPtr _hiddenIcons;
    private bool _cursorsHidden;
    private Native.POINT _savedCursor;
    private bool _hasSavedCursor;

    private static string MarkerPath => Path.Combine(AppSettings.Folder, "stage.active");

    public void Enter()
    {
        _hasSavedCursor = Native.GetCursorPos(out _savedCursor);
        _previousForeground = Native.GetForegroundWindow();
        _pidIgnored.Clear();
        WriteMarker();
        MinimizeAppWindows();
        HideTaskbars();
        HideIcons();
        HideCursors();
        ClampCursorToCorner();
        FocusDesktop();
    }

    /// <summary>Called periodically while locked: re-hides anything that popped up.</summary>
    public void Enforce()
    {
        if (MinimizeAppWindows() > 0) FocusDesktop();
        HideTaskbars();
        if (_hiddenIcons == IntPtr.Zero || !Native.IsWindow(_hiddenIcons) || Native.IsWindowVisible(_hiddenIcons))
            HideIcons();
        ClampCursorToCorner();
    }

    /// <summary>Dismisses any open Start Menu / shell flyout (e.g. after pressing Win during Hello) and re-enforces stage.</summary>
    public void DismissStartAndEnforce()
    {
        var progman = Native.FindWindow("Progman", null);
        if (progman != IntPtr.Zero) WindowsHello.ForceForeground(progman);
        MinimizeAppWindows();
        HideTaskbars();
        if (_hiddenIcons == IntPtr.Zero || !Native.IsWindow(_hiddenIcons) || Native.IsWindowVisible(_hiddenIcons))
            HideIcons();
        RehideCursorsAndClamp();
    }

    /// <summary>Called every 50 ms while Windows Hello is open so taskbars and icons stay hidden.</summary>
    public void EnforceDuringHello()
    {
        HideTaskbars();
        if (_hiddenIcons == IntPtr.Zero || !Native.IsWindow(_hiddenIcons) || Native.IsWindowVisible(_hiddenIcons))
            HideIcons();
    }

    /// <summary>Restores visible cursor strictly confined inside the Windows Hello dialog rectangle.</summary>
    internal void ShowCursorsConfinedTo(Native.RECT rect)
    {
        Native.ClipCursor(ref rect);
        if (_cursorsHidden)
        {
            RestoreCursors();
            _cursorsHidden = false;
        }
    }

    /// <summary>Re-hides the cursor and clamps it back to a 1x1 pixel corner.</summary>
    public void RehideCursorsAndClamp()
    {
        ClampCursorToCorner();
        if (!_cursorsHidden) HideCursors();
    }

    public void Exit()
    {
        Native.ClipCursor(IntPtr.Zero);
        if (_hasSavedCursor) Native.SetCursorPos(_savedCursor.X, _savedCursor.Y);
        _hasSavedCursor = false;
        RestoreCursors();
        _cursorsHidden = false;
        ShowIcons();
        ShowTaskbars();

        // Restore all windows simultaneously via ShowWindowAsync so heavy apps (Chrome, VS Code,
        // Discord) never block the daemon UI thread sequentially during the unlock dissolve.
        var toReenable = new List<IntPtr>(_minimized.Count);
        for (int i = _minimized.Count - 1; i >= 0; i--)
        {
            var h = _minimized[i];
            if (Native.IsWindow(h) && Native.IsIconic(h))
            {
                SetTransitionsDisabled(h, true);
                Native.ShowWindowAsync(h, Native.SW_RESTORE);
                toReenable.Add(h);
            }
        }
        foreach (var h in toReenable)
            SetTransitionsDisabled(h, false);

        _minimized.Clear();
        _minimizedSet.Clear();

        if (_previousForeground != IntPtr.Zero && Native.IsWindow(_previousForeground))
            WindowsHello.ForceForeground(_previousForeground);
        _previousForeground = IntPtr.Zero;
        DeleteMarker();
    }

    /// <summary>Best-effort cleanup if a previous run ended while the stage was active.</summary>
    public static void RecoverIfNeeded()
    {
        Native.ClipCursor(IntPtr.Zero);
        RestoreCursors();
        if (!File.Exists(MarkerPath)) return;
        try
        {
            var text = File.ReadAllText(MarkerPath);
            ShowTaskbars();
            if (text.Contains("icons"))
            {
                var lv = FindDesktopListView();
                if (lv != IntPtr.Zero) Native.ShowWindow(lv, Native.SW_SHOW);
            }
        }
        catch { }
        DeleteMarker();
    }

    // ---- Windows -----------------------------------------------------------

    private int MinimizeAppWindows()
    {
        var targets = new List<IntPtr>();
        var sb = new StringBuilder(256);
        Native.EnumWindows((h, _) =>
        {
            if (IsAppWindow(h, sb)) targets.Add(h);
            return true;
        }, IntPtr.Zero);

        // Minimize all app windows in parallel via ShowWindowAsync so locking never stutters waiting
        // on individual app message pumps.
        foreach (var h in targets)
        {
            SetTransitionsDisabled(h, true);
            Native.ShowWindowAsync(h, Native.SW_MINIMIZE);
            if (_minimizedSet.Add(h)) _minimized.Add(h);
        }
        foreach (var h in targets)
            SetTransitionsDisabled(h, false);
        return targets.Count;
    }

    private static void SetTransitionsDisabled(IntPtr h, bool disabled)
    {
        int val = disabled ? 1 : 0;
        Native.DwmSetWindowAttribute(h, Native.DWMWA_TRANSITIONS_FORCEDISABLED, ref val, sizeof(int));
    }

    private bool IsAppWindow(IntPtr h, StringBuilder sb)
    {
        if (!Native.IsWindowVisible(h) || Native.IsIconic(h)) return false;
        if (Native.GetWindow(h, Native.GW_OWNER) != IntPtr.Zero) return false;
        long ex = Native.GetWindowLongPtr(h, Native.GWL_EXSTYLE).ToInt64();
        if ((ex & Native.WS_EX_TOOLWINDOW) != 0 || (ex & Native.WS_EX_NOACTIVATE) != 0) return false;
        if (Native.DwmGetWindowAttribute(h, Native.DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0) return false;
        if (!Native.GetWindowRect(h, out var r) || r.Right - r.Left <= 1 || r.Bottom - r.Top <= 1) return false;

        sb.Clear();
        Native.GetClassName(h, sb, sb.Capacity);
        if (IgnoredClasses.Contains(sb.ToString())) return false;

        Native.GetWindowThreadProcessId(h, out uint pid);
        if (pid == _ownPid) return false;
        if (!_pidIgnored.TryGetValue(pid, out bool ignored))
        {
            ignored = IsProcessIgnored(pid);
            _pidIgnored[pid] = ignored;
        }
        return !ignored;
    }

    private bool IsProcessIgnored(uint pid)
    {
        IntPtr h = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (h == IntPtr.Zero) return false;
        try
        {
            _pathBuf.Clear();
            uint cap = (uint)_pathBuf.Capacity;
            if (!Native.QueryFullProcessImageName(h, 0, _pathBuf, ref cap) || cap == 0) return false;
            string name = Path.GetFileNameWithoutExtension(_pathBuf.ToString());
            return IgnoredProcesses.Contains(name);
        }
        catch
        {
            return false;
        }
        finally
        {
            Native.CloseHandle(h);
        }
    }

    private static void FocusDesktop()
    {
        var progman = Native.FindWindow("Progman", null);
        if (progman != IntPtr.Zero) Native.SetForegroundWindow(progman);
    }

    // ---- Taskbar -----------------------------------------------------------

    private static IEnumerable<IntPtr> Taskbars()
    {
        var main = Native.FindWindow("Shell_TrayWnd", null);
        if (main != IntPtr.Zero) yield return main;
        IntPtr h = IntPtr.Zero;
        while ((h = Native.FindWindowEx(IntPtr.Zero, h, "Shell_SecondaryTrayWnd", null)) != IntPtr.Zero)
            yield return h;
    }

    private static void HideTaskbars()
    {
        foreach (var t in Taskbars())
            if (Native.IsWindowVisible(t)) Native.ShowWindow(t, Native.SW_HIDE);
    }

    private static void ShowTaskbars()
    {
        foreach (var t in Taskbars()) Native.ShowWindow(t, Native.SW_SHOW);
    }

    // ---- Desktop icons -----------------------------------------------------

    private static IntPtr FindDesktopListView()
    {
        var progman = Native.FindWindow("Progman", null);
        var defView = Native.FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
        if (defView == IntPtr.Zero)
        {
            IntPtr w = IntPtr.Zero;
            while ((w = Native.FindWindowEx(IntPtr.Zero, w, "WorkerW", null)) != IntPtr.Zero)
            {
                defView = Native.FindWindowEx(w, IntPtr.Zero, "SHELLDLL_DefView", null);
                if (defView != IntPtr.Zero) break;
            }
        }
        return defView == IntPtr.Zero ? IntPtr.Zero : Native.FindWindowEx(defView, IntPtr.Zero, "SysListView32", null);
    }

    private void HideIcons()
    {
        var lv = FindDesktopListView();
        if (lv != IntPtr.Zero && Native.IsWindowVisible(lv))
        {
            Native.ShowWindow(lv, Native.SW_HIDE);
            _hiddenIcons = lv;
            WriteMarker();
        }
    }

    private void ShowIcons()
    {
        if (_hiddenIcons == IntPtr.Zero) return;
        var lv = Native.IsWindow(_hiddenIcons) ? _hiddenIcons : FindDesktopListView();
        if (lv != IntPtr.Zero) Native.ShowWindow(lv, Native.SW_SHOW);
        _hiddenIcons = IntPtr.Zero;
    }

    // ---- Cursor ------------------------------------------------------------

    private static void ClampCursorToCorner()
    {
        var corner = new Native.RECT { Left = 0, Top = 0, Right = 1, Bottom = 1 };
        Native.ClipCursor(ref corner);
    }

    private void HideCursors()
    {
        var hInst = Native.GetModuleHandle(null);
        foreach (var id in CursorIds)
        {
            var blank = Native.CreateCursor(hInst, 0, 0, 32, 32, BlankCursorAnd, BlankCursorXor);
            if (blank != IntPtr.Zero && !Native.SetSystemCursor(blank, id))
                Native.DestroyCursor(blank);
        }
        _cursorsHidden = true;
    }

    private static void RestoreCursors() => Native.SystemParametersInfo(Native.SPI_SETCURSORS, 0, IntPtr.Zero, 0);

    // ---- Crash marker ------------------------------------------------------

    private void WriteMarker()
    {
        try
        {
            Directory.CreateDirectory(AppSettings.Folder);
            File.WriteAllText(MarkerPath, _hiddenIcons != IntPtr.Zero ? "taskbar icons" : "taskbar");
        }
        catch { }
    }

    private static void DeleteMarker()
    {
        try { File.Delete(MarkerPath); } catch { }
    }
}
