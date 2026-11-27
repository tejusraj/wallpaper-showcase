using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Windows.Forms;
using WallpaperShowcase.Interop;

namespace WallpaperShowcase.UI;

/// <summary>
/// Subtle zero-WPF wrong-password tactile feedback on the locked showcase:
/// a tiny soft dot that gently shakes and fades out in ~300 ms at up to 120 Hz
/// without revealing password length or allocating per-frame GDI bitmaps.
/// </summary>
public static class WrongPasswordPulse
{
    private static PulseForm? _active;

    public static void ShowBrief()
    {
        try
        {
            if (_active != null && !_active.IsDisposed)
            {
                _active.Restart();
                return;
            }
            _active = new PulseForm(() => _active = null);
            _active.Show();
        }
        catch { }
    }

    private sealed class PulseForm : Form
    {
        private readonly Action _onDone;
        private readonly System.Windows.Forms.Timer _timer;
        private readonly Stopwatch _sw = Stopwatch.StartNew();
        private readonly int _size;
        private readonly int _baseX;
        private readonly int _baseY;
        private IntPtr _hBmp;
        private bool _hiResTimer;

        public PulseForm(Action onDone)
        {
            _onDone = onDone;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;

            float scale = DeviceDpi / 96f;
            _size = Math.Max(16, (int)Math.Round(18 * scale));
            using (var bmp = RenderDot(_size))
                _hBmp = bmp.GetHbitmap(Color.FromArgb(0));

            var screen = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            _baseX = screen.Left + (screen.Width - _size) / 2;
            _baseY = screen.Bottom - _size - (int)Math.Round(34 * scale);

            _timer = new System.Windows.Forms.Timer { Interval = 8 };
            _timer.Tick += OnTick;
        }

        public void Restart()
        {
            _sw.Restart();
            Push(0, 0);
        }

        private void EndHiRes()
        {
            if (_hiResTimer) { _hiResTimer = false; try { Native.timeEndPeriod(1); } catch { } }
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

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            if (Native.timeBeginPeriod(1) == 0) _hiResTimer = true;
            _sw.Restart();
            Push(0, 0);
            _timer.Start();
        }

        private void OnTick(object? sender, EventArgs e)
        {
            if (IsDisposed) return;
            double ms = _sw.Elapsed.TotalMilliseconds;
            if (ms >= 300.0)
            {
                _timer.Stop();
                Close();
                Dispose();
                _onDone();
                return;
            }

            double alphaNorm = ms < 60.0 ? ms / 60.0 : 1.0 - (ms - 60.0) / 240.0;
            byte alpha = (byte)Math.Clamp(Math.Round(alphaNorm * 210.0), 0, 255);
            double shake = Math.Sin(ms / 24.0 * Math.PI) * 4.0 * (1.0 - ms / 300.0);
            Push((int)Math.Round(shake), alpha);
        }

        private static Bitmap RenderDot(int size)
        {
            var bmp = new Bitmap(size, size, PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(bmp);
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float pad = size * 0.22f;
            using var outer = new SolidBrush(Color.FromArgb(75, 0xE3, 0x6B, 0x70));
            using var core = new SolidBrush(Color.FromArgb(235, 0xE3, 0x6B, 0x70));
            g.FillEllipse(outer, 1, 1, size - 2, size - 2);
            g.FillEllipse(core, pad, pad, size - pad * 2, size - pad * 2);
            return bmp;
        }

        private void Push(int dx, byte alpha)
        {
            if (_hBmp == IntPtr.Zero || IsDisposed || !IsHandleCreated) return;
            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            IntPtr memDc = Native.CreateCompatibleDC(screenDc);
            IntPtr oldBmp = IntPtr.Zero;
            try
            {
                oldBmp = Native.SelectObject(memDc, _hBmp);
                var sz = new Native.SIZE { cx = _size, cy = _size };
                var src = new Native.POINT { X = 0, Y = 0 };
                var dst = new Native.POINT { X = _baseX + dx, Y = _baseY };
                var blend = new Native.BLENDFUNCTION
                {
                    BlendOp = Native.AC_SRC_OVER,
                    BlendFlags = 0,
                    SourceConstantAlpha = alpha,
                    AlphaFormat = Native.AC_SRC_ALPHA,
                };
                Native.UpdateLayeredWindow(Handle, screenDc, ref dst, ref sz, memDc, ref src, 0, ref blend, Native.ULW_ALPHA);
            }
            finally
            {
                if (oldBmp != IntPtr.Zero) Native.SelectObject(memDc, oldBmp);
                Native.DeleteDC(memDc);
                Native.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                EndHiRes();
                _timer.Stop();
                _timer.Dispose();
                if (_hBmp != IntPtr.Zero)
                {
                    Native.DeleteObject(_hBmp);
                    _hBmp = IntPtr.Zero;
                }
            }
            base.Dispose(disposing);
        }
    }
}
