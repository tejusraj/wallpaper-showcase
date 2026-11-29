using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using WallpaperShowcase.Interop;

namespace WallpaperShowcase.UI;

/// <summary>
/// Zero-WPF, DWM VSync-locked crossfade veil across all monitors.
/// Syncs layered alpha updates directly to DwmFlush() so fades run at exact monitor refresh
/// rate (60 / 120 / 144 / 240 Hz) with zero WM_TIMER jitter and zero CPU bitmap copies.
/// </summary>
public static class TransitionVeil
{
    public static async Task RunAsync(Action swapAction, int fadeInMs = 130, int fadeOutMs = 210, int settleMs = 45)
    {
        VeilForm? veil = null;
        bool swapped = false;
        try
        {
            var bounds = SystemInformation.VirtualScreen;
            veil = new VeilForm(bounds);
            veil.Show();
            var hwnd = veil.Handle;
            Native.SetLayeredWindowAttributes(hwnd, 0, 0, Native.LWA_ALPHA);

            await AnimateAlphaVSyncAsync(hwnd, 0, 255, fadeInMs, easeOut: true);

            swapped = true;
            swapAction();

            // Let parallel ShowWindowAsync minimizes/restores settle cleanly behind the opaque veil.
            if (settleMs > 0) await Task.Delay(settleMs);

            await AnimateAlphaVSyncAsync(hwnd, 255, 0, fadeOutMs, easeOut: false);
        }
        catch
        {
            if (!swapped)
            {
                try { swapAction(); } catch { }
            }
        }
        finally
        {
            try { veil?.Close(); veil?.Dispose(); } catch { }
        }
    }

    private static Task AnimateAlphaVSyncAsync(IntPtr hwnd, byte from, byte to, int durationMs, bool easeOut)
    {
        if (hwnd == IntPtr.Zero || durationMs <= 0)
        {
            if (hwnd != IntPtr.Zero) Native.SetLayeredWindowAttributes(hwnd, 0, to, Native.LWA_ALPHA);
            return Task.CompletedTask;
        }

        // SetLayeredWindowAttributes is thread-safe in Win32k; pacing it with DwmFlush on a worker
        // gives silky VSync-locked 60/120/144/240 Hz frames without blocking the WinForms UI loop.
        return Task.Run(() =>
        {
            var sw = Stopwatch.StartNew();
            byte lastAlpha = from;
            while (true)
            {
                if (Native.DwmFlush() != 0)
                    Thread.Sleep(8);

                double t = Math.Clamp(sw.Elapsed.TotalMilliseconds / durationMs, 0.0, 1.0);
                double eased = easeOut
                    ? 1.0 - Math.Pow(1.0 - t, 3.2)
                    : (t < 0.5 ? 8.0 * t * t * t * t : 1.0 - Math.Pow(-2.0 * t + 2.0, 4.0) / 2.0);

                byte alpha = (byte)Math.Clamp(Math.Round(from + (to - from) * eased), 0, 255);
                if (alpha != lastAlpha || t >= 1.0)
                {
                    lastAlpha = alpha;
                    if (!Native.SetLayeredWindowAttributes(hwnd, 0, alpha, Native.LWA_ALPHA))
                        break;
                }

                if (t >= 1.0) break;
            }
        });
    }

    private sealed class VeilForm : Form
    {
        public VeilForm(Rectangle bounds)
        {
            FormBorderStyle = FormBorderStyle.None;
            BackColor = Color.FromArgb(8, 9, 12);
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            Bounds = bounds;
            DoubleBuffered = false;
        }

        protected override bool ShowWithoutActivation => true;

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ExStyle |= (int)(Native.WS_EX_LAYERED | Native.WS_EX_TRANSPARENT | Native.WS_EX_TOOLWINDOW | Native.WS_EX_NOACTIVATE);
                return cp;
            }
        }
    }
}
