using System;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Windows.Security.Credentials.UI;
using WallpaperShowcase.Interop;

namespace WallpaperShowcase.Core;

public enum HelloOutcome
{
    Verified,
    /// <summary>User pressed Esc, clicked Cancel, or dialog timed out — return to clean locked wallpaper.</summary>
    Canceled,
    /// <summary>Retries exhausted or security violation — fall back to Windows lock screen.</summary>
    Tampered,
    Unavailable,
}

public static class WindowsHello
{
    private const string CredDialogClass = "Credential Dialog Xaml Host";
    private const int VK_ESCAPE = 0x1B;
    private const int VK_LWIN = 0x5B, VK_RWIN = 0x5C;

    /// <summary>
    /// Pre-loads WinRT activation metadata and queries Windows Hello availability once on daemon
    /// startup so the first unlock prompt after boot opens smoothly with minimal cold-start latency.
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
        try
        {
            ForceForeground(ownerHwnd);
            var op = UserConsentVerifierInterop.RequestVerificationForWindowAsync(ownerHwnd, message);
            var task = op.AsTask();
            _ = task.ContinueWith(t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            var finished = await Task.WhenAny(task, Task.Delay(timeout));
            if (finished != task)
            {
                try { op.Cancel(); } catch { }
                return false;
            }
            return task.Result == UserConsentVerificationResult.Verified;
        }
        catch (Exception ex)
        {
            Logger.Write("Hello test error: " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Opens Windows Hello with zero WPF dependency and throttled focus management (never hammers
    /// AttachThreadInput), confines cursor and mouse-hook clicks strictly inside the Hello dialog,
    /// lets Esc dismiss cleanly at any moment, and dismisses back to locked wallpaper on focus loss.
    /// </summary>
    internal static async Task<HelloOutcome> VerifyGuardedAsync(
        string message,
        DesktopStage stage,
        Action<bool, Native.RECT> setHelloMouseBounds,
        Action onDialogVisible,
        CancellationToken escapeToken,
        TimeSpan timeout)
    {
        var primary = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
        using var host = new Form
        {
            FormBorderStyle = FormBorderStyle.None,
            ShowInTaskbar = false,
            TopMost = true,
            StartPosition = FormStartPosition.Manual,
            Bounds = new Rectangle(primary.Left + primary.Width / 2, primary.Top + primary.Height / 2, 1, 1),
            Opacity = 0,
        };

        host.Show();
        var hostHwnd = host.Handle;
        ForceForeground(hostHwnd);

        int userEscaped = 0; // accessed across hook & UI threads via Volatile
        bool credFocusedOnce = false;
        bool notifiedVisible = false;
        long focusLostTick = 0;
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
            var cred = Native.FindWindow(CredDialogClass, null);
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

            // Fast 25 ms polling only until Hello appears & receives focus (instant cursor unlock),
            // then relaxes to 100 ms so it adds near-zero CPU/input overhead during biometric/PIN entry.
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

                var credHwnd = Native.FindWindow(CredDialogClass, null);
                long elapsed = now - startTick;

                if (credHwnd != IntPtr.Zero && Native.IsWindowVisible(credHwnd))
                {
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
                        else if (elapsed < 4500)
                        {
                            // Gently nudge foreground at most once every 320 ms (max 4 times) so we NEVER
                            // hammer AttachThreadInput on CredentialUIBroker's XAML animation thread.
                            if (foregroundAttempts < 4 && now - lastForegroundAttemptTick >= 320)
                            {
                                lastForegroundAttemptTick = now;
                                foregroundAttempts++;
                                ForceForeground(credHwnd);
                            }
                        }
                        else
                        {
                            Volatile.Write(ref userEscaped, 1);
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
                        else if (now - focusLostTick >= 180)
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
                else if (elapsed > 5000)
                {
                    Volatile.Write(ref userEscaped, 1);
                    DismissHelloWindow();
                }
            };
            guard.Start();

            var finished = await Task.WhenAny(task, cancelWait.Task, Task.Delay(timeout));
            if (finished != task)
            {
                DismissHelloWindow();
                await Task.WhenAny(task, Task.Delay(200));
            }

            if (task.IsCompleted && task.Status == TaskStatus.RanToCompletion && task.Result == UserConsentVerificationResult.Verified)
                return HelloOutcome.Verified;

            if (Volatile.Read(ref userEscaped) != 0 || !task.IsCompleted || task.Status != TaskStatus.RanToCompletion)
                return HelloOutcome.Canceled;

            return task.Result switch
            {
                UserConsentVerificationResult.Verified => HelloOutcome.Verified,
                UserConsentVerificationResult.RetriesExhausted => HelloOutcome.Tampered,
                UserConsentVerificationResult.DeviceNotPresent
                    or UserConsentVerificationResult.NotConfiguredForUser
                    or UserConsentVerificationResult.DisabledByPolicy => HelloOutcome.Unavailable,
                _ => HelloOutcome.Canceled,
            };
        }
        catch (Exception ex)
        {
            Logger.Write("Hello error: " + ex.Message);
            return HelloOutcome.Canceled;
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
            Native.keybd_event(0, 0, 0x0002, UIntPtr.Zero);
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
