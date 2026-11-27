using System;
using System.Diagnostics;
using System.Drawing;
using System.Threading.Tasks;
using System.Windows.Forms;
using WallpaperShowcase.Interop;

namespace WallpaperShowcase.UI;

/// <summary>
/// Zero-WPF, DWM hardware-composited crossfade veil across all monitors.
/// Uses WS_EX_LAYERED + SetLayeredWindowAttributes (LWA_ALPHA) so DWM interpolates opacity
/// directly on the GPU with zero CPU bitmap copies.
/// </summary>
public static class TransitionVeil
{
    public static async Task RunAsync(Action swapAction, int fadeInMs = 140, int fadeOutMs = 220)
    {
        VeilForm? veil = null;
        bool swapped = false;
        bool hiRes = false;
        try
        {
            hiRes = Native.timeBeginPeriod(1) == 0;
            var bounds = SystemInformation.VirtualScreen;
            veil = new VeilForm(bounds);
            veil.Show();
            var hwnd = veil.Handle;
            Native.SetLayeredWindowAttributes(hwnd, 0, 0, Native.LWA_ALPHA);

            await AnimateAlphaAsync(hwnd, 0, 255, fadeInMs, easeOut: true);

            swapped = true;
            swapAction();

            // Allow DWM one composition tick to present the new desktop behind the opaque veil.
            await Task.Delay(20);

            await AnimateAlphaAsync(hwnd, 255, 0, fadeOutMs, easeOut: false);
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
            if (hiRes) { try { Native.timeEndPeriod(1); } catch { } }
        }
    }

    private static Task AnimateAlphaAsync(IntPtr hwnd, byte from, byte to, int durationMs, bool easeOut)
    {
        if (hwnd == IntPtr.Zero || durationMs <= 0)
        {
            if (hwnd != IntPtr.Zero) Native.SetLayeredWindowAttributes(hwnd, 0, to, Native.LWA_ALPHA);
            return Task.CompletedTask;
        }

        var tcs = new TaskCompletionSource<bool>();
        var sw = Stopwatch.StartNew();
        var timer = new System.Windows.Forms.Timer { Interval = 6 };
        timer.Tick += (_, _) =>
        {
            double t = Math.Clamp(sw.Elapsed.TotalMilliseconds / durationMs, 0.0, 1.0);
            double eased = easeOut
                ? 1.0 - Math.Pow(1.0 - t, 3.0)
                : (t < 0.5 ? 4.0 * t * t * t : 1.0 - Math.Pow(-2.0 * t + 2.0, 3.0) / 2.0);

            byte alpha = (byte)Math.Clamp(Math.Round(from + (to - from) * eased), 0, 255);
            Native.SetLayeredWindowAttributes(hwnd, 0, alpha, Native.LWA_ALPHA);

            if (t >= 1.0)
            {
                timer.Stop();
                timer.Dispose();
                tcs.TrySetResult(true);
            }
        };
        timer.Start();
        return tcs.Task;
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
