using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Windows.Forms;
using WallpaperShowcase.Interop;

namespace WallpaperShowcase.UI;

/// <summary>
/// Optional minimal transparent ambient clock overlay (zero WPF, UpdateLayeredWindow ARGB).
/// Redraws only when the minute changes (~0% CPU) and is completely disposed when unlocked (0 KB tray RAM).
/// </summary>
public sealed class AmbientClock : IDisposable
{
    private ClockForm? _form;

    public void Show(string corner, bool use24Hour)
    {
        Hide();
        _form = new ClockForm(corner, use24Hour);
        _form.Show();
    }

    public void Reposition() => _form?.Reposition();

    public void SetVisible(bool visible)
    {
        if (_form == null || _form.IsDisposed) return;
        if (visible) _form.Show();
        else _form.Hide();
    }

    public void Hide()
    {
        if (_form == null) return;
        var f = _form;
        _form = null;
        try { f.Close(); f.Dispose(); } catch { }
    }

    public void Dispose() => Hide();

    private sealed class ClockForm : Form
    {
        private readonly string _corner;
        private readonly bool _use24Hour;
        private readonly System.Windows.Forms.Timer _minuteTimer;
        private readonly System.Windows.Forms.Timer _fadeTimer;
        private readonly Stopwatch _fadeSw = new();

        private Bitmap? _surface;
        private int _lastMinute = -1;
        private byte _alpha;

        public ClockForm(string corner, bool use24Hour)
        {
            _corner = corner;
            _use24Hour = use24Hour;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;

            _minuteTimer = new System.Windows.Forms.Timer { Interval = 1000 };
            _minuteTimer.Tick += (_, _) => UpdateIfMinuteChanged();

            _fadeTimer = new System.Windows.Forms.Timer { Interval = 16 };
            _fadeTimer.Tick += OnFadeTick;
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
            _alpha = 0;
            RenderSurface(DateTime.Now);
            PushLayered();
            _fadeSw.Restart();
            _fadeTimer.Start();
            _minuteTimer.Start();
        }

        public void Reposition()
        {
            if (IsDisposed || !IsHandleCreated) return;
            PushLayered();
        }

        private void OnFadeTick(object? sender, EventArgs e)
        {
            if (IsDisposed) return;
            double t = Math.Clamp(_fadeSw.Elapsed.TotalMilliseconds / 260.0, 0.0, 1.0);
            double eased = 1.0 - Math.Pow(1.0 - t, 3.0);
            _alpha = (byte)Math.Round(235 * eased);
            PushLayered();
            if (t >= 1.0) _fadeTimer.Stop();
        }

        private void UpdateIfMinuteChanged()
        {
            if (IsDisposed || !IsHandleCreated) return;
            var now = DateTime.Now;
            if (now.Minute == _lastMinute) return;
            RenderSurface(now);
            PushLayered();
        }

        private void RenderSurface(DateTime now)
        {
            _lastMinute = now.Minute;
            float scale = DeviceDpi / 96f;
            int w = (int)Math.Round(360 * scale);
            int h = (int)Math.Round(126 * scale);

            _surface?.Dispose();
            var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(bmp);
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            bool rightAlign = _corner is "TopRight" or "BottomRight";
            string timeText = _use24Hour ? now.ToString("HH:mm") : now.ToString("h:mm");
            string ampm = _use24Hour ? "" : now.ToString("tt");
            string dateText = now.ToString("dddd, MMM d");

            using var timeFont = new Font("Segoe UI Variable Display", 44f, FontStyle.Regular, GraphicsUnit.Point);
            using var ampmFont = new Font("Segoe UI Variable Text", 13f, FontStyle.Regular, GraphicsUnit.Point);
            using var dateFont = new Font("Segoe UI Variable Text", 13f, FontStyle.Regular, GraphicsUnit.Point);

            var timeSize = g.MeasureString(timeText, timeFont);
            var ampmSize = ampm.Length > 0 ? g.MeasureString(ampm, ampmFont) : SizeF.Empty;
            var dateSize = g.MeasureString(dateText, dateFont);

            float pad = 16f * scale;
            float totalTimeW = timeSize.Width + (ampm.Length > 0 ? ampmSize.Width - 6f * scale : 0);
            float timeX = rightAlign ? w - pad - totalTimeW : pad;
            float timeY = 4f * scale;
            float dateX = rightAlign ? w - pad - dateSize.Width : pad + 4f * scale;
            float dateY = timeY + timeSize.Height - 10f * scale;

            // Soft layered shadow so white text stays crisp over bright or animated wallpapers.
            using (var shadowFar = new SolidBrush(Color.FromArgb(65, 0, 0, 0)))
            using (var shadowNear = new SolidBrush(Color.FromArgb(120, 0, 0, 0)))
            {
                float d1 = 2f * scale;
                float d2 = 4f * scale;
                g.DrawString(timeText, timeFont, shadowFar, timeX + d2, timeY + d2);
                g.DrawString(timeText, timeFont, shadowNear, timeX + d1, timeY + d1);
                if (ampm.Length > 0)
                {
                    float ax = timeX + timeSize.Width - 8f * scale;
                    float ay = timeY + timeSize.Height - ampmSize.Height - 12f * scale;
                    g.DrawString(ampm, ampmFont, shadowNear, ax + d1, ay + d1);
                }
                g.DrawString(dateText, dateFont, shadowFar, dateX + d2, dateY + d2);
                g.DrawString(dateText, dateFont, shadowNear, dateX + d1, dateY + d1);
            }

            using (var white = new SolidBrush(Color.FromArgb(248, 255, 255, 255)))
            using (var softWhite = new SolidBrush(Color.FromArgb(215, 255, 255, 255)))
            {
                g.DrawString(timeText, timeFont, white, timeX, timeY);
                if (ampm.Length > 0)
                {
                    float ax = timeX + timeSize.Width - 8f * scale;
                    float ay = timeY + timeSize.Height - ampmSize.Height - 12f * scale;
                    g.DrawString(ampm, ampmFont, softWhite, ax, ay);
                }
                g.DrawString(dateText, dateFont, softWhite, dateX, dateY);
            }

            _surface = bmp;
        }

        private void PushLayered()
        {
            if (_surface == null || IsDisposed || !IsHandleCreated) return;

            var screen = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            float scale = DeviceDpi / 96f;
            int marginX = (int)Math.Round(34 * scale);
            int marginY = (int)Math.Round(30 * scale);

            int x = _corner is "TopRight" or "BottomRight"
                ? screen.Right - _surface.Width - marginX
                : screen.Left + marginX;
            int y = _corner is "TopLeft" or "TopRight"
                ? screen.Top + marginY
                : screen.Bottom - _surface.Height - marginY;

            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            IntPtr memDc = Native.CreateCompatibleDC(screenDc);
            IntPtr hBitmap = IntPtr.Zero;
            IntPtr oldBitmap = IntPtr.Zero;
            try
            {
                hBitmap = _surface.GetHbitmap(Color.FromArgb(0));
                oldBitmap = Native.SelectObject(memDc, hBitmap);
                var size = new Native.SIZE { cx = _surface.Width, cy = _surface.Height };
                var src = new Native.POINT { X = 0, Y = 0 };
                var dst = new Native.POINT { X = x, Y = y };
                var blend = new Native.BLENDFUNCTION
                {
                    BlendOp = Native.AC_SRC_OVER,
                    BlendFlags = 0,
                    SourceConstantAlpha = _alpha,
                    AlphaFormat = Native.AC_SRC_ALPHA,
                };
                Native.UpdateLayeredWindow(Handle, screenDc, ref dst, ref size, memDc, ref src, 0, ref blend, Native.ULW_ALPHA);
            }
            finally
            {
                if (oldBitmap != IntPtr.Zero) Native.SelectObject(memDc, oldBitmap);
                if (hBitmap != IntPtr.Zero) Native.DeleteObject(hBitmap);
                Native.DeleteDC(memDc);
                Native.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _minuteTimer.Stop();
                _minuteTimer.Dispose();
                _fadeTimer.Stop();
                _fadeTimer.Dispose();
                _surface?.Dispose();
                _surface = null;
            }
            base.Dispose(disposing);
        }
    }
}
