using System;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.Windows.Forms;
using WallpaperShowcase.Interop;

namespace WallpaperShowcase.UI;

/// <summary>
/// Zero-WPF Windows 11 notification pill in the bottom-right corner with native DWM rounded corners,
/// system dark/light styling, smooth accent-colored progress ring, and GPU-composited alpha slide-in/out.
/// </summary>
public sealed class PreLockPill : IDisposable
{
    private PillForm? _form;
    private bool _closing;

    public bool IsVisible => _form != null && !_form.IsDisposed && !_closing;

    public void Show(long deadlineTick, long totalMs)
    {
        if (_form != null && !_form.IsDisposed && !_closing)
        {
            _form.UpdateTiming(deadlineTick, totalMs);
            return;
        }

        if (_form != null)
        {
            try { _form.Close(); _form.Dispose(); } catch { }
            _form = null;
            _closing = false;
        }

        _form = new PillForm(deadlineTick, totalMs);
        _form.Show();
    }

    public void Hide(bool immediate = false)
    {
        if (_form == null || _form.IsDisposed || _closing) return;
        var f = _form;
        if (immediate)
        {
            _form = null;
            _closing = false;
            try { f.Close(); f.Dispose(); } catch { }
            return;
        }

        _closing = true;
        f.FadeOutAndClose(() =>
        {
            if (_form == f) _form = null;
            _closing = false;
        });
    }

    public void Dispose() => Hide(immediate: true);

    private sealed class PillForm : Form
    {
        private readonly bool _dark;
        private readonly Color _bg;
        private readonly Color _border;
        private readonly Color _primaryText;
        private readonly Color _secondaryText;
        private readonly Color _ringTrack;
        private readonly Color _ringAccent;
        private readonly Font _titleFont;
        private readonly Font _subFont;
        private readonly Font _secFont;
        private readonly System.Windows.Forms.Timer _animTimer;
        private readonly int _targetTop;
        private readonly int _slideOffset;

        private long _deadlineTick;
        private long _totalMs;
        private readonly Stopwatch _fadeSw = Stopwatch.StartNew();
        private bool _fadingOut;
        private byte _startAlpha = 242;
        private Action? _onClosed;

        public PillForm(long deadlineTick, long totalMs)
        {
            _deadlineTick = deadlineTick;
            _totalMs = Math.Max(1, totalMs);

            _dark = WinTheme.ShellIsDark;
            var accent = WinTheme.Accent;
            _ringAccent = _dark ? WinTheme.Shade(accent, 0.35) : WinTheme.Shade(accent, -0.1);
            _bg = _dark ? Color.FromArgb(0x2B, 0x2B, 0x2B) : Color.FromArgb(0xF9, 0xF9, 0xF9);
            _border = _dark ? Color.FromArgb(0x45, 0x45, 0x45) : Color.FromArgb(0xDD, 0xDD, 0xDD);
            _primaryText = _dark ? Color.White : Color.FromArgb(0x1A, 0x1A, 0x1A);
            _secondaryText = _dark ? Color.FromArgb(0xC8, 0xC8, 0xC8) : Color.FromArgb(0x5F, 0x5F, 0x5F);
            _ringTrack = _dark ? Color.FromArgb(0x4A, 0x4A, 0x4A) : Color.FromArgb(0xDF, 0xDF, 0xDF);

            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            DoubleBuffered = true;
            BackColor = _bg;
            StartPosition = FormStartPosition.Manual;

            float scale = DeviceDpi / 96f;
            int w = (int)Math.Round(332 * scale);
            int h = (int)Math.Round(66 * scale);
            _slideOffset = (int)Math.Round(12 * scale);
            int margin = (int)Math.Round(18 * scale);

            var work = Screen.PrimaryScreen?.WorkingArea ?? new Rectangle(0, 0, 1920, 1080);
            _targetTop = work.Bottom - h - margin;
            Bounds = new Rectangle(work.Right - w - margin, _targetTop + _slideOffset, w, h);

            _titleFont = new Font("Segoe UI Variable Text", 9.75f, FontStyle.Bold, GraphicsUnit.Point);
            _subFont = new Font("Segoe UI Variable Text", 8.75f, FontStyle.Regular, GraphicsUnit.Point);
            _secFont = new Font("Segoe UI Variable Text", 8.5f, FontStyle.Bold, GraphicsUnit.Point);

            _animTimer = new System.Windows.Forms.Timer { Interval = 16 };
            _animTimer.Tick += OnTick;
        }

        public void UpdateTiming(long deadlineTick, long totalMs)
        {
            _deadlineTick = deadlineTick;
            _totalMs = Math.Max(1, totalMs);
        }

        public void FadeOutAndClose(Action onClosed)
        {
            _onClosed = onClosed;
            _fadingOut = true;
            _startAlpha = 242;
            _fadeSw.Restart();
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
            WinTheme.ApplyWindowChrome(Handle, useShellDark: true);
            Native.SetLayeredWindowAttributes(Handle, 0, 0, Native.LWA_ALPHA);
            _fadeSw.Restart();
            _animTimer.Start();
        }

        private void OnTick(object? sender, EventArgs e)
        {
            if (IsDisposed) return;

            if (!_fadingOut)
            {
                double t = Math.Clamp(_fadeSw.Elapsed.TotalMilliseconds / 220.0, 0.0, 1.0);
                double eased = 1.0 - Math.Pow(1.0 - t, 3.0);
                byte alpha = (byte)Math.Round(242 * eased);
                Native.SetLayeredWindowAttributes(Handle, 0, alpha, Native.LWA_ALPHA);
                int y = _targetTop + (int)Math.Round(_slideOffset * (1.0 - eased));
                if (Top != y) Top = y;
            }
            else
            {
                double t = Math.Clamp(_fadeSw.Elapsed.TotalMilliseconds / 150.0, 0.0, 1.0);
                double eased = t * t * t;
                byte alpha = (byte)Math.Clamp(Math.Round(_startAlpha * (1.0 - eased)), 0, 255);
                Native.SetLayeredWindowAttributes(Handle, 0, alpha, Native.LWA_ALPHA);
                Top = _targetTop + (int)Math.Round(_slideOffset * eased);
                if (t >= 1.0)
                {
                    _animTimer.Stop();
                    Close();
                    Dispose();
                    _onClosed?.Invoke();
                    return;
                }
            }

            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = TextRenderingHint.ClearTypeGridFit;

            float scale = DeviceDpi / 96f;

            // Crisp 1 px subtle border matching Windows 11 flyouts
            using (var borderPen = new Pen(_border, 1f))
                g.DrawRectangle(borderPen, 0, 0, Width - 1, Height - 1);

            // Progress ring
            float ringSize = 30f * scale;
            float ringX = 16f * scale;
            float ringY = (Height - ringSize) / 2f;
            float stroke = 2.6f * scale;

            using (var trackPen = new Pen(_ringTrack, stroke))
                g.DrawEllipse(trackPen, ringX, ringY, ringSize, ringSize);

            long remaining = Math.Max(0, _deadlineTick - Environment.TickCount64);
            float fraction = (float)Math.Clamp(remaining / (double)_totalMs, 0.0, 1.0);
            if (fraction > 0.002f)
            {
                using var arcPen = new Pen(_ringAccent, stroke)
                {
                    StartCap = LineCap.Round,
                    EndCap = LineCap.Round,
                };
                g.DrawArc(arcPen, ringX, ringY, ringSize, ringSize, -90f, fraction * 360f);
            }

            int secs = Math.Max(0, (int)Math.Ceiling(remaining / 1000.0));
            using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
            using (var secBrush = new SolidBrush(_primaryText))
                g.DrawString(secs.ToString(), _secFont, secBrush, new RectangleF(ringX, ringY + 0.5f * scale, ringSize, ringSize), sf);

            // Title & subtitle
            float textX = ringX + ringSize + 14f * scale;
            float titleY = 14f * scale;
            float subY = 34f * scale;
            using (var titleBrush = new SolidBrush(_primaryText))
                g.DrawString("Showcase is about to start", _titleFont, titleBrush, textX, titleY);
            using (var subBrush = new SolidBrush(_secondaryText))
                g.DrawString("Move the mouse or press any key to stay", _subFont, subBrush, textX, subY);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _animTimer.Stop();
                _animTimer.Dispose();
                _titleFont.Dispose();
                _subFont.Dispose();
                _secFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
