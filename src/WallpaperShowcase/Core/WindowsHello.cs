using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Security.Credentials.UI;
using WallpaperShowcase.Interop;

namespace WallpaperShowcase.Core;

public enum HelloOutcome
{
    Verified,
    /// <summary>User pressed Esc, clicked Cancel, or focus shifted — return cleanly to locked wallpaper.</summary>
    Canceled,
    /// <summary>Retries exhausted or security violation — fall back to Windows lock screen.</summary>
    Tampered,
    /// <summary>Windows Hello is unavailable, offline, or stayed unresponsive even after refreshing.</summary>
    Unavailable,
}

public static class WindowsHello
{
    private const string CredDialogClass = "Credential Dialog Xaml Host";
    private const string BrokerProcessName = "CredentialUIBroker";
    private const int VK_ESCAPE = 0x1B;
    private const int VK_LWIN = 0x5B, VK_RWIN = 0x5C;

    private const long FirstOpenTimeoutMs = 4_200;
    private const long RetryOpenTimeoutMs = 3_200;
    private const long HungDialogTimeoutMs = 1_500;
    private const long FocusStuckTimeoutMs = 4_500;

    private enum AttemptStatus
    {
        Verified,
        Canceled,
        Tampered,
        Unavailable,
        StuckOrBusy,
    }

    /// <summary>
    /// Pre-loads WinRT activation metadata and queries Windows Hello availability (zero UI, zero focus change)
    /// on startup, after sleep/wake, and periodically during long locks so prompts stay snappy.
    /// </summary>
    public static async Task WarmUpAsync()
    {
        try { _ = await UserConsentVerifier.CheckAvailabilityAsync().AsTask().ConfigureAwait(false); }
        catch { }
    }

    public static async Task<(bool Available, string Message)> GetAvailabilityAsync()
    {
        try
        {
            var a = await UserConsentVerifier.CheckAvailabilityAsync();
            return a switch
            {
                UserConsentVerifierAvailability.Available => (true, "Windows Hello is ready (fingerprint / PIN)."),
                UserConsentVerifierAvailability.DeviceNotPresent => (false, "No Windows Hello device found."),
                UserConsentVerifierAvailability.NotConfiguredForUser => (false, "Windows Hello isn't set up. Add a fingerprint or PIN in Settings › Accounts › Sign-in options."),
                UserConsentVerifierAvailability.DisabledByPolicy => (false, "Windows Hello is disabled by policy."),
                UserConsentVerifierAvailability.DeviceBusy => (false, "Windows Hello device is currently busy."),
                _ => (false, "Windows Hello is unavailable."),
            };
        }
        catch
        {
            return (false, "Windows Hello is unavailable.");
        }
    }

    public static async Task<bool> TestForHandleAsync(IntPtr ownerHwnd, string message, TimeSpan timeout)
    {
        for (int attempt = 0; attempt < 2; attempt++)
        {
            try
            {
                ForceForeground(ownerHwnd);
                Native.AllowSetForegroundWindow(Native.ASFW_ANY);
                var op = UserConsentVerifierInterop.RequestVerificationForWindowAsync(ownerHwnd, message);
                var task = op.AsTask();
                _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
                var finished = await Task.WhenAny(task, Task.Delay(timeout));
                if (finished != task)
                {
                    try { op.Cancel(); } catch { }
                    await EnsureCredDialogRemovedAsync(forceKillBroker: true);
                    return false;
                }

                var result = task.Result;
                if (result == UserConsentVerificationResult.Verified) return true;
                if (result == UserConsentVerificationResult.DeviceBusy && attempt == 0)
                {
                    Logger.Write("Hello test busy — refreshing CredentialUIBroker and retrying");
                    await ResetStuckBrokerAsync();
                    continue;
                }
                return false;
            }
            catch (Exception ex)
            {
                Logger.Write("Hello test error: " + ex.Message);
                if (attempt == 0)
                {
                    await ResetStuckBrokerAsync();
                    continue;
                }
                return false;
            }
        }
        return false;
    }

    /// <summary>
    /// Opens Windows Hello reliably even after multi-hour locks:
    /// - Uses EnumWindows (never FindWindow) so hidden/cached Credential Dialog hosts never mask the real dialog.
    /// - Calls AllowSetForegroundWindow(ASFW_ANY) and uses a non-zero-alpha host + unblocked foreground nudge
    ///   so out-of-proc CredentialUIBroker always receives foreground focus even after hours of idle lock.
    /// - Auto-refreshes CredentialUIBroker once on stall, hang, or DeviceBusy, and guarantees complete cleanup
    ///   on Esc, timeout, or offline failure so a frozen dialog never traps you.
    /// </summary>
    internal static async Task<HelloOutcome> VerifyGuardedAsync(
        string message,
        DesktopStage stage,
        Action<bool, Native.RECT> setHelloMouseBounds,
        Action onDialogVisible,
        Action onRefreshing,
        CancellationToken escapeToken,
        TimeSpan timeout)
    {
        // Only reset pre-flight if a VISIBLE orphaned Hello dialog is stuck on screen
        // (never kill a healthy hidden cached CredentialUIBroker).
        if (FindVisibleHelloWindow() != IntPtr.Zero)
        {
            Logger.Write("Found stale visible Windows Hello dialog before open — resetting broker");
            await ResetStuckBrokerAsync();
            if (escapeToken.IsCancellationRequested) return HelloOutcome.Canceled;
        }

        for (int attempt = 0; attempt < 2; attempt++)
        {
            long openTimeout = attempt == 0 ? FirstOpenTimeoutMs : RetryOpenTimeoutMs;
            var status = await RunSingleGuardedAttemptAsync(
                message, stage, setHelloMouseBounds, onDialogVisible, escapeToken, openTimeout, timeout);

            switch (status)
            {
                case AttemptStatus.Verified:
                    return HelloOutcome.Verified;
                case AttemptStatus.Canceled:
                    return HelloOutcome.Canceled;
                case AttemptStatus.Tampered:
                    return HelloOutcome.Tampered;
                case AttemptStatus.Unavailable:
                    return HelloOutcome.Unavailable;
                case AttemptStatus.StuckOrBusy:
                    if (escapeToken.IsCancellationRequested) return HelloOutcome.Canceled;
                    if (attempt == 0)
                    {
                        Logger.Write("Windows Hello stalled or busy — refreshing broker and retrying once");
                        try { onRefreshing(); } catch { }
                        setHelloMouseBounds(false, default);
                        stage.RehideCursorsAndClamp();
                        await ResetStuckBrokerAsync();
                        if (escapeToken.IsCancellationRequested) return HelloOutcome.Canceled;
                        continue;
                    }
                    Logger.Write("Windows Hello still unresponsive after refresh — falling back to password");
                    await EnsureCredDialogRemovedAsync(forceKillBroker: true);
                    return HelloOutcome.Unavailable;
            }
        }

        return HelloOutcome.Unavailable;
    }

    private static async Task<AttemptStatus> RunSingleGuardedAttemptAsync(
        string message,
        DesktopStage stage,
        Action<bool, Native.RECT> setHelloMouseBounds,
        Action onDialogVisible,
        CancellationToken escapeToken,
        long openTimeoutMs,
        TimeSpan timeout)
    {
        var primary = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        // Opacity = 0.01 (effectively invisible 1x1 pixel) ensures Windows 11 DWM treats the owner HWND
        // as an active visible window capable of holding and transferring foreground focus to CredentialUIBroker.
        using var host = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            ShowInTaskbar = false,
            TopMost = true,
            StartPosition = FormStartPosition.Manual,
            Bounds = new Rectangle(primary.Left + primary.Width / 2, primary.Top + primary.Height / 2, 1, 1),
            Opacity = 0.01,
        };

        host.Show();
        var hostHwnd = host.Handle;
        ForceForeground(hostHwnd);
        Native.AllowSetForegroundWindow(Native.ASFW_ANY);

        int userEscaped = 0;
        int stuckDetected = 0;
        bool credFocusedOnce = false;
        bool notifiedVisible = false;
        long focusLostTick = 0;
        long hungSinceTick = 0;
        long lastForegroundAttemptTick = 0;
        long lastEnforceTick = 0;
        int foregroundAttempts = 0;
        long startTick = Environment.TickCount64;
        var cancelWait = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);

        Windows.Foundation.IAsyncOperation<UserConsentVerificationResult>? op = null;
        System.Windows.Forms.Timer? guard = null;

        void DismissHelloWindow()
        {
            try { op?.Cancel(); } catch { }
            var cred = FindVisibleHelloWindow();
            if (cred != IntPtr.Zero) Native.PostMessage(cred, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
            cancelWait.TrySetResult(true);
        }

        using var reg = escapeToken.Register(() =>
        {
            Volatile.Write(ref userEscaped, 1);
            DismissHelloWindow();
        });

        try
        {
            op = UserConsentVerifierInterop.RequestVerificationForWindowAsync(hostHwnd, message);
            var task = op.AsTask();
            _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);

            // Fast 25 ms polling until Hello appears & receives focus, then relaxes to 100 ms.
            guard = new System.Windows.Forms.Timer { Interval = 25 };
            guard.Tick += (_, _) =>
            {
                if (task.IsCompleted) return;
                long now = Environment.TickCount64;

                if (now - lastEnforceTick >= 250)
                {
                    lastEnforceTick = now;
                    stage.EnforceDuringHello();
                }

                if ((Native.GetAsyncKeyState(VK_ESCAPE) & 0x8000) != 0
                    || (Native.GetAsyncKeyState(VK_LWIN) & 0x8000) != 0
                    || (Native.GetAsyncKeyState(VK_RWIN) & 0x8000) != 0)
                {
                    Volatile.Write(ref userEscaped, 1);
                    DismissHelloWindow();
                    return;
                }

                var credHwnd = FindVisibleHelloWindow();
                long elapsed = now - startTick;

                if (credHwnd != IntPtr.Zero)
                {
                    // Detect a frozen/unresponsive Windows Hello dialog and trigger automatic refresh.
                    if (Native.IsHungAppWindow(credHwnd))
                    {
                        if (hungSinceTick == 0) hungSinceTick = now;
                        else if (now - hungSinceTick >= HungDialogTimeoutMs)
                        {
                            Volatile.Write(ref stuckDetected, 1);
                            DismissHelloWindow();
                            return;
                        }
                    }
                    else
                    {
                        hungSinceTick = 0;
                    }

                    if (!notifiedVisible)
                    {
                        notifiedVisible = true;
                        try { onDialogVisible(); } catch { }
                    }

                    Native.GetWindowThreadProcessId(credHwnd, out uint credPid);
                    var fg = Native.GetForegroundWindow();
                    uint fgPid = 0;
                    if (fg != IntPtr.Zero) Native.GetWindowThreadProcessId(fg, out fgPid);

                    bool credHasFocus = fgPid == credPid && credPid != 0;

                    if (credHasFocus && Native.GetWindowRect(credHwnd, out var rect) && rect.Right - rect.Left > 20 && rect.Bottom - rect.Top > 20)
                    {
                        stage.ShowCursorsConfinedTo(rect);
                        setHelloMouseBounds(true, rect);
                    }
                    else
                    {
                        setHelloMouseBounds(false, default);
                        stage.RehideCursorsAndClamp();
                    }

                    if (!credFocusedOnce)
                    {
                        if (credHasFocus)
                        {
                            credFocusedOnce = true;
                            focusLostTick = 0;
                            if (guard.Interval != 100) guard.Interval = 100;
                        }
                        else if (elapsed < FocusStuckTimeoutMs)
                        {
                            if (foregroundAttempts < 5 && now - lastForegroundAttemptTick >= 350)
                            {
                                lastForegroundAttemptTick = now;
                                foregroundAttempts++;
                                Native.AllowSetForegroundWindow(Native.ASFW_ANY);
                                ForceForeground(credHwnd);
                            }
                        }
                        else
                        {
                            Volatile.Write(ref stuckDetected, 1);
                            DismissHelloWindow();
                        }
                    }
                    else if (credHasFocus || fg == hostHwnd)
                    {
                        focusLostTick = 0;
                    }
                    else if (Volatile.Read(ref userEscaped) == 0)
                    {
                        if (focusLostTick == 0)
                        {
                            focusLostTick = now;
                        }
                        else if (now - focusLostTick >= 200)
                        {
                            Volatile.Write(ref userEscaped, 1);
                            DismissHelloWindow();
                        }
                    }
                }
                else if (credFocusedOnce)
                {
                    setHelloMouseBounds(false, default);
                    stage.RehideCursorsAndClamp();
                }
                else if (elapsed >= openTimeoutMs)
                {
                    // Never appeared within openTimeoutMs — broker is stuck/offline, trigger auto-refresh.
                    Volatile.Write(ref stuckDetected, 1);
                    DismissHelloWindow();
                }
            };
            guard.Start();

            var finished = await Task.WhenAny(task, cancelWait.Task, Task.Delay(timeout));
            bool timedOut = finished != task && Volatile.Read(ref userEscaped) == 0 && Volatile.Read(ref stuckDetected) == 0;
            if (finished != task)
            {
                DismissHelloWindow();
                await Task.WhenAny(task, Task.Delay(200));
            }

            if (task.IsCompleted && task.Status == TaskStatus.RanToCompletion && task.Result == UserConsentVerificationResult.Verified)
                return AttemptStatus.Verified;

            if (Volatile.Read(ref stuckDetected) != 0)
            {
                await EnsureCredDialogRemovedAsync(forceKillBroker: true);
                return AttemptStatus.StuckOrBusy;
            }

            if (Volatile.Read(ref userEscaped) != 0 || timedOut)
            {
                await EnsureCredDialogRemovedAsync(forceKillBroker: true);
                return AttemptStatus.Canceled;
            }

            if (!task.IsCompleted || task.Status != TaskStatus.RanToCompletion)
            {
                await EnsureCredDialogRemovedAsync(forceKillBroker: true);
                return AttemptStatus.StuckOrBusy;
            }

            return task.Result switch
            {
                UserConsentVerificationResult.Verified => AttemptStatus.Verified,
                UserConsentVerificationResult.RetriesExhausted => AttemptStatus.Tampered,
                UserConsentVerificationResult.DeviceBusy => AttemptStatus.StuckOrBusy,
                UserConsentVerificationResult.DeviceNotPresent
                    or UserConsentVerificationResult.NotConfiguredForUser
                    or UserConsentVerificationResult.DisabledByPolicy => AttemptStatus.Unavailable,
                _ => AttemptStatus.Canceled,
            };
        }
        catch (Exception ex)
        {
            Logger.Write("Hello attempt error: " + ex.Message);
            await EnsureCredDialogRemovedAsync(forceKillBroker: true);
            return AttemptStatus.StuckOrBusy;
        }
        finally
        {
            guard?.Stop();
            guard?.Dispose();
            setHelloMouseBounds(false, default);
            stage.RehideCursorsAndClamp();
            try { host.Close(); } catch { }
        }
    }

    /// <summary>
    /// Enumerates top-level windows to locate the actually VISIBLE Windows Hello prompt
    /// (Credential Dialog Xaml Host or visible CredentialUIBroker window), avoiding the Win32
    /// FindWindow pitfall where a hidden cached host window masks the active prompt after long idle.
    /// </summary>
    private static IntPtr FindVisibleHelloWindow()
    {
        IntPtr found = IntPtr.Zero;
        var cls = new StringBuilder(64);
        var pathBuf = new StringBuilder(260);

        Native.EnumWindows((h, _) =>
        {
            if (!Native.IsWindowVisible(h) || Native.IsIconic(h)) return true;
            if (!Native.GetWindowRect(h, out var r) || r.Right - r.Left < 80 || r.Bottom - r.Top < 80) return true;

            cls.Clear();
            Native.GetClassName(h, cls, cls.Capacity);
            string className = cls.ToString();
            if (string.Equals(className, CredDialogClass, StringComparison.OrdinalIgnoreCase))
            {
                found = h;
                return false;
            }

            if (string.Equals(className, "Windows.UI.Core.CoreWindow", StringComparison.OrdinalIgnoreCase)
                || string.Equals(className, "ApplicationFrameWindow", StringComparison.OrdinalIgnoreCase))
            {
                Native.GetWindowThreadProcessId(h, out uint pid);
                if (pid != 0 && IsCredentialBrokerProcess(pid, pathBuf))
                {
                    found = h;
                    return false;
                }
            }

            return true;
        }, IntPtr.Zero);

        return found;
    }

    private static bool IsCredentialBrokerProcess(uint pid, StringBuilder pathBuf)
    {
        IntPtr hProc = Native.OpenProcess(Native.PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
        if (hProc == IntPtr.Zero) return false;
        try
        {
            pathBuf.Clear();
            uint cap = (uint)pathBuf.Capacity;
            if (!Native.QueryFullProcessImageName(hProc, 0, pathBuf, ref cap) || cap == 0) return false;
            string name = Path.GetFileNameWithoutExtension(pathBuf.ToString());
            return string.Equals(name, BrokerProcessName, StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
        finally
        {
            Native.CloseHandle(hProc);
        }
    }

    /// <summary>
    /// Ensures any leftover/frozen Windows Hello dialog is truly gone. If it ignores WM_CLOSE
    /// for more than ~180 ms, terminates only the current session's hung CredentialUIBroker process.
    /// </summary>
    private static async Task EnsureCredDialogRemovedAsync(bool forceKillBroker)
    {
        var cred = FindVisibleHelloWindow();
        if (cred == IntPtr.Zero) return;

        Native.PostMessage(cred, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);
        for (int i = 0; i < 6; i++)
        {
            await Task.Delay(30);
            if (FindVisibleHelloWindow() == IntPtr.Zero) return;
        }

        if (forceKillBroker)
        {
            TerminateSessionCredentialBrokers();
            await Task.Delay(80);
        }
    }

    /// <summary>Closes any lingering dialog and resets the current user's CredentialUIBroker so Windows spawns a fresh one.</summary>
    private static async Task ResetStuckBrokerAsync()
    {
        var cred = FindVisibleHelloWindow();
        if (cred != IntPtr.Zero)
            Native.PostMessage(cred, Native.WM_CLOSE, IntPtr.Zero, IntPtr.Zero);

        TerminateSessionCredentialBrokers();
        await Task.Delay(180);
    }

    private static void TerminateSessionCredentialBrokers()
    {
        try
        {
            int mySession = Process.GetCurrentProcess().SessionId;
            foreach (var p in Process.GetProcessesByName(BrokerProcessName))
            {
                try
                {
                    if (p.SessionId == mySession)
                    {
                        p.Kill();
                        p.WaitForExit(350);
                    }
                }
                catch { }
                finally
                {
                    p.Dispose();
                }
            }
        }
        catch { }
    }

    public static void ForceForeground(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero) return;
        var fg = Native.GetForegroundWindow();
        if (fg == hwnd) return;

        uint curThread = Native.GetCurrentThreadId();
        uint fgThread = fg != IntPtr.Zero ? Native.GetWindowThreadProcessId(fg, out _) : 0;
        bool attached = false;
        if (fgThread != 0 && fgThread != curThread)
            attached = Native.AttachThreadInput(curThread, fgThread, true);
        try
        {
            Native.keybd_event(0, 0, 0x0002, (UIntPtr)(ulong)InputBlocker.SelfForegroundTag.ToInt64());
            Native.BringWindowToTop(hwnd);
            Native.SetForegroundWindow(hwnd);
        }
        catch { }
        finally
        {
            if (attached) Native.AttachThreadInput(curThread, fgThread, false);
        }
    }
}
