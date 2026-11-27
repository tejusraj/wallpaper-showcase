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
/// Caches GDI+ fonts, brushes, and HBITMAP across animation frames for silky 120 Hz fade-in
/// and zero per-second GDI allocation churn.
/// </summary>
public sealed class AmbientClock : IDisposable
{
    private ClockForm? _form;

    public void Show(
        string corner,
        bool use24Hour,
        string size = "Medium",
        int opacityPercent = 92,
        bool showSeconds = false,
        string fontName = "Segoe UI Variable Display")
    {
        Hide();
        _form = new ClockForm(corner, use24Hour, size, opacityPercent, showSeconds, fontName);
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
        private readonly float _sizeScale;
        private readonly byte _targetAlpha;
        private readonly bool _showSeconds;
        private readonly Font _timeFont;
        private readonly Font _subFont;
        private readonly SolidBrush _shadowFar = new(Color.FromArgb(65, 0, 0, 0));
        private readonly SolidBrush _shadowNear = new(Color.FromArgb(120, 0, 0, 0));
        private readonly SolidBrush _white = new(Color.FromArgb(248, 255, 255, 255));
        private readonly SolidBrush _softWhite = new(Color.FromArgb(215, 255, 255, 255));
        private readonly System.Windows.Forms.Timer _tickTimer;
        private readonly System.Windows.Forms.Timer _fadeTimer;
        private readonly Stopwatch _fadeSw = new();

        private IntPtr _hBitmap;
        private int _surfaceW;
        private int _surfaceH;
        private int _lastUnit = -1;
        private byte _alpha;
        private bool _hiResTimer;

        public ClockForm(string corner, bool use24Hour, string size, int opacityPercent, bool showSeconds, string fontName)
        {
            _corner = corner;
            _use24Hour = use24Hour;
            _sizeScale = size switch { "Small" => 0.78f, "Large" => 1.24f, _ => 1.0f };
            _targetAlpha = (byte)Math.Clamp(Math.Round(255.0 * Math.Clamp(opacityPercent, 30, 100) / 100.0), 40, 255);
            _showSeconds = showSeconds;
            string safeFont = string.IsNullOrWhiteSpace(fontName) ? "Segoe UI Variable Display" : fontName;

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;

            _timeFont = new Font(safeFont, 44f * _sizeScale, FontStyle.Regular, GraphicsUnit.Point);
            _subFont = new Font("Segoe UI Variable Text", 13f * _sizeScale, FontStyle.Regular, GraphicsUnit.Point);

            _tickTimer = new System.Windows.Forms.Timer { Interval = showSeconds ? 250 : 1000 };
            _tickTimer.Tick += (_, _) => UpdateIfTimeChanged();

            _fadeTimer = new System.Windows.Forms.Timer { Interval = 8 };
            _fadeTimer.Tick += OnFadeTick;
        }

        private void EndHiRes()
        {
            if (_hiResTimer) { _hiResTimer = false; try { Native.timeEndPeriod(1); } catch { } }
        }

        private void ReleaseBitmap()
        {
            if (_hBitmap != IntPtr.Zero)
            {
                Native.DeleteObject(_hBitmap);
                _hBitmap = IntPtr.Zero;
            }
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
            if (Native.timeBeginPeriod(1) == 0) _hiResTimer = true;
            _fadeSw.Restart();
            _fadeTimer.Start();
            _tickTimer.Start();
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
            _alpha = (byte)Math.Round(_targetAlpha * eased);
            PushLayered();
            if (t >= 1.0)
            {
                _fadeTimer.Stop();
                EndHiRes();
            }
        }

        private void UpdateIfTimeChanged()
        {
            if (IsDisposed || !IsHandleCreated) return;
            var now = DateTime.Now;
            int unit = _showSeconds ? now.Second : now.Minute;
            if (unit == _lastUnit) return;
            RenderSurface(now);
            PushLayered();
        }

        private void RenderSurface(DateTime now)
        {
            _lastUnit = _showSeconds ? now.Second : now.Minute;
            float scale = DeviceDpi / 96f;

            int w = (int)Math.Round((_showSeconds ? 470 : 380) * _sizeScale * scale);
            int h = (int)Math.Round(132 * _sizeScale * scale);

            using var bmp = new Bitmap(w, h, PixelFormat.Format32bppPArgb);
            using var g = Graphics.FromImage(bmp);
            g.Clear(Color.Transparent);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

            bool rightAlign = _corner is "TopRight" or "BottomRight";
            string timeFormat = _use24Hour
                ? (_showSeconds ? "HH:mm:ss" : "HH:mm")
                : (_showSeconds ? "h:mm:ss" : "h:mm");
            string timeText = now.ToString(timeFormat);
            string ampm = _use24Hour ? "" : now.ToString("tt");
            string dateText = now.ToString("dddd, MMM d");

            var timeSize = g.MeasureString(timeText, _timeFont);
            var ampmSize = ampm.Length > 0 ? g.MeasureString(ampm, _subFont) : SizeF.Empty;
            var dateSize = g.MeasureString(dateText, _subFont);

            float pad = 16f * scale;
            float totalTimeW = timeSize.Width + (ampm.Length > 0 ? ampmSize.Width - 6f * scale : 0);
            float timeX = rightAlign ? w - pad - totalTimeW : pad;
            float timeY = 4f * scale;
            float dateX = rightAlign ? w - pad - dateSize.Width : pad + 4f * scale;
            float dateY = timeY + timeSize.Height - 10f * scale;

            float d1 = 2f * scale;
            float d2 = 4f * scale;
            g.DrawString(timeText, _timeFont, _shadowFar, timeX + d2, timeY + d2);
            g.DrawString(timeText, _timeFont, _shadowNear, timeX + d1, timeY + d1);
            if (ampm.Length > 0)
            {
                float ax = timeX + timeSize.Width - 8f * scale;
                float ay = timeY + timeSize.Height - ampmSize.Height - 12f * scale;
                g.DrawString(ampm, _subFont, _shadowNear, ax + d1, ay + d1);
            }
            g.DrawString(dateText, _subFont, _shadowFar, dateX + d2, dateY + d2);
            g.DrawString(dateText, _subFont, _shadowNear, dateX + d1, dateY + d1);

            g.DrawString(timeText, _timeFont, _white, timeX, timeY);
            if (ampm.Length > 0)
            {
                float ax = timeX + timeSize.Width - 8f * scale;
                float ay = timeY + timeSize.Height - ampmSize.Height - 12f * scale;
                g.DrawString(ampm, _subFont, _softWhite, ax, ay);
            }
            g.DrawString(dateText, _subFont, _softWhite, dateX, dateY);

            ReleaseBitmap();
            _hBitmap = bmp.GetHbitmap(Color.FromArgb(0));
            _surfaceW = w;
            _surfaceH = h;
        }

        private void PushLayered()
        {
            if (_hBitmap == IntPtr.Zero || IsDisposed || !IsHandleCreated) return;

            var screen = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            float scale = DeviceDpi / 96f;
            int marginX = (int)Math.Round(34 * scale);
            int marginY = (int)Math.Round(30 * scale);

            int x = _corner is "TopRight" or "BottomRight"
                ? screen.Right - _surfaceW - marginX
                : screen.Left + marginX;
            int y = _corner is "TopLeft" or "TopRight"
                ? screen.Top + marginY
                : screen.Bottom - _surfaceH - marginY;

            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            IntPtr memDc = Native.CreateCompatibleDC(screenDc);
            IntPtr oldBitmap = IntPtr.Zero;
            try
            {
                oldBitmap = Native.SelectObject(memDc, _hBitmap);
                var size = new Native.SIZE { cx = _surfaceW, cy = _surfaceH };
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
                Native.DeleteDC(memDc);
                Native.ReleaseDC(IntPtr.Zero, screenDc);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                EndHiRes();
                _tickTimer.Stop();
                _tickTimer.Dispose();
                _fadeTimer.Stop();
                _fadeTimer.Dispose();
                ReleaseBitmap();
                _timeFont.Dispose();
                _subFont.Dispose();
                _shadowFar.Dispose();
                _shadowNear.Dispose();
                _white.Dispose();
                _softWhite.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
