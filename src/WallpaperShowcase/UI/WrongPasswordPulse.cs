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
/// Ultra-smooth zero-WPF per-pixel ARGB feedback pill on the locked wallpaper screen.
/// Renders frosted dark glass with a feathered drop shadow, crisp top bevel, semantic accent,
/// visual remaining-attempt dots, inline Caps Lock badge, 120 Hz damped-spring shake on wrong
/// password, and instant Windows Hello opening feedback. Releases 100% of RAM once dismissed.
/// </summary>
public static class WrongPasswordPulse
{
    private enum PillKind { Error, CapsLock, Warning, HelloOpening }

    private static FeedbackPillForm? _active;

    /// <summary>Shows a damped-spring wrong-password pill with remaining attempt pips and optional Caps Lock badge.</summary>
    public static void ShowWrongPassword(int remainingAttempts, int maxAttempts, bool capsLockOn)
    {
        string primary = "Incorrect password";
        string secondary = remainingAttempts <= 1
            ? "Last attempt"
            : $"{remainingAttempts} attempts left";
        ShowInternal(PillKind.Error, primary, secondary, remainingAttempts, maxAttempts, capsLockOn, shake: true, holdMs: 1450);
    }

    /// <summary>Shows a discreet translucent "Caps Lock is on" pill while typing or toggling Caps Lock.</summary>
    public static void ShowCapsLockNotice()
    {
        if (_active != null && !_active.IsDisposed && _active.IsHigherPriorityThan(PillKind.CapsLock)) return;
        ShowInternal(PillKind.CapsLock, "Caps Lock is on", "", 0, 0, capsBadge: false, shake: false, holdMs: 2100);
    }

    /// <summary>Smoothly fades out a Caps Lock notice the moment Caps Lock is turned off.</summary>
    public static void HideCapsLockNotice()
    {
        if (_active != null && !_active.IsDisposed && _active.CurrentKind == PillKind.CapsLock)
            _active.BeginFadeOut();
    }

    /// <summary>Shows an immediate frosted status pill while Windows Hello spins up (0 ms feedback).</summary>
    public static void ShowHelloOpening()
    {
        ShowInternal(PillKind.HelloOpening, "Opening Windows Hello…", "", 0, 0, capsBadge: false, shake: false, holdMs: 5000);
    }

    /// <summary>Updates the frosted status pill when automatically refreshing a stalled Windows Hello prompt.</summary>
    public static void ShowHelloRefreshing()
    {
        ShowInternal(PillKind.HelloOpening, "Refreshing Windows Hello…", "", 0, 0, capsBadge: false, shake: false, holdMs: 5000);
    }

    /// <summary>Shows a calm fallback notice if Windows Hello is offline or stayed stuck after refreshing.</summary>
    public static void ShowHelloUnavailable()
    {
        ShowInternal(PillKind.Warning, "Windows Hello unavailable", "Type password to unlock", 0, 0, capsBadge: false, shake: false, holdMs: 2400);
    }

    /// <summary>Smoothly dismisses the Windows Hello opening pill once the OS prompt is visible.</summary>
    public static void HideHelloOpening()
    {
        if (_active != null && !_active.IsDisposed && _active.CurrentKind == PillKind.HelloOpening)
            _active.BeginFadeOut();
    }

    /// <summary>Immediately closes and frees any visible feedback pill (e.g. on unlock or exit).</summary>
    public static void HideImmediate()
    {
        var f = _active;
        _active = null;
        if (f != null && !f.IsDisposed)
        {
            try { f.Close(); f.Dispose(); } catch { }
        }
    }

    private static void ShowInternal(
        PillKind kind,
        string primary,
        string secondary,
        int remainingAttempts,
        int maxAttempts,
        bool capsBadge,
        bool shake,
        int holdMs)
    {
        try
        {
            if (_active != null && !_active.IsDisposed)
            {
                _active.Present(kind, primary, secondary, remainingAttempts, maxAttempts, capsBadge, shake, holdMs);
                return;
            }
            _active = new FeedbackPillForm(kind, primary, secondary, remainingAttempts, maxAttempts, capsBadge, shake, holdMs, () => _active = null);
            _active.Show();
        }
        catch { }
    }

    private sealed class FeedbackPillForm : Form
    {
        private const double FadeInMs = 110.0;
        private const double ShakeMs = 340.0;
        private const double FadeOutMs = 220.0;

        private readonly Action _onDone;
        private readonly System.Windows.Forms.Timer _timer;
        private readonly Stopwatch _sw = Stopwatch.StartNew();
        private readonly Font _primaryFont;
        private readonly Font _secondaryFont;
        private readonly Font _badgeFont;

        private IntPtr _hBmp;
        private int _bmpW;
        private int _bmpH;
        private int _baseX;
        private int _baseY;
        private int _slidePx;
        private string _renderKey = "";
        private PillKind _kind;
        private bool _shake;
        private double _holdMs;
        private bool _forcingFadeOut;
        private double _fadeOutStartMs;
        private byte _fadeOutStartAlpha = 255;
        private byte _lastAlpha;
        private bool _hiResTimer;

        public PillKind CurrentKind => _kind;

        public bool IsHigherPriorityThan(PillKind incoming)
            => !_forcingFadeOut && _kind != incoming && (_kind == PillKind.Error || _kind == PillKind.HelloOpening);

        public FeedbackPillForm(
            PillKind kind, string primary, string secondary,
            int remainingAttempts, int maxAttempts, bool capsBadge,
            bool shake, int holdMs, Action onDone)
        {
            _onDone = onDone;
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;

            _primaryFont = new Font("Segoe UI Variable Text", 9.5f, FontStyle.Bold, GraphicsUnit.Point);
            _secondaryFont = new Font("Segoe UI Variable Text", 9.25f, FontStyle.Regular, GraphicsUnit.Point);
            _badgeFont = new Font("Segoe UI Variable Text", 7.5f, FontStyle.Bold, GraphicsUnit.Point);
            _timer = new System.Windows.Forms.Timer { Interval = 8 };
            _timer.Tick += OnTick;

            PrepareSurface(kind, primary, secondary, remainingAttempts, maxAttempts, capsBadge, shake, holdMs);
        }

        public void Present(
            PillKind kind, string primary, string secondary,
            int remainingAttempts, int maxAttempts, bool capsBadge,
            bool shake, int holdMs)
        {
            PrepareSurface(kind, primary, secondary, remainingAttempts, maxAttempts, capsBadge, shake, holdMs);
            BeginHiRes();
            _timer.Interval = 8;
            _sw.Restart();
            if (!_timer.Enabled) _timer.Start();
            Push(0, 0, Math.Max(_lastAlpha, (byte)48));
        }

        public void BeginFadeOut()
        {
            if (_forcingFadeOut || IsDisposed) return;
            _forcingFadeOut = true;
            _fadeOutStartMs = _sw.Elapsed.TotalMilliseconds;
            _fadeOutStartAlpha = _lastAlpha;
            BeginHiRes();
            _timer.Interval = 8;
        }

        private void PrepareSurface(
            PillKind kind, string primary, string secondary,
            int remainingAttempts, int maxAttempts, bool capsBadge,
            bool shake, int holdMs)
        {
            _kind = kind;
            _shake = shake;
            _holdMs = holdMs;
            _forcingFadeOut = false;

            string key = $"{kind}|{primary}|{secondary}|{remainingAttempts}|{maxAttempts}|{capsBadge}";
            if (_hBmp == IntPtr.Zero || _renderKey != key)
            {
                _renderKey = key;
                RenderPillSurface(kind, primary, secondary, remainingAttempts, maxAttempts, capsBadge);
            }
        }

        private void RenderPillSurface(
            PillKind kind, string primary, string secondary,
            int remainingAttempts, int maxAttempts, bool capsBadge)
        {
            float s = DeviceDpi / 96f;
            _slidePx = Math.Max(4, (int)Math.Round(7 * s));

            SizeF primarySz, secondarySz, badgeSz;
            using (var tmp = new Bitmap(1, 1))
            using (var tg = Graphics.FromImage(tmp))
            {
                tg.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                primarySz = tg.MeasureString(primary, _primaryFont, 500, StringFormat.GenericTypographic);
                secondarySz = secondary.Length > 0
                    ? tg.MeasureString(secondary, _secondaryFont, 300, StringFormat.GenericTypographic)
                    : SizeF.Empty;
                badgeSz = capsBadge
                    ? tg.MeasureString("CAPS ON", _badgeFont, 120, StringFormat.GenericTypographic)
                    : SizeF.Empty;
            }

            bool showPips = kind == PillKind.Error && maxAttempts is >= 2 and <= 10;
            float padX = 16f * s;
            float iconW = 14f * s;
            float iconGap = 9f * s;
            float sepGap = 9f * s;
            float sepW = secondary.Length > 0 ? 3f * s : 0f;
            float pipDiameter = 5.2f * s;
            float pipSpacing = 4.2f * s;
            float pipsBlockW = showPips ? (maxAttempts * pipDiameter + (maxAttempts - 1) * pipSpacing) : 0f;
            float pipsGap = showPips ? 11f * s : 0f;
            float badgePadX = 6.5f * s;
            float badgeW = capsBadge ? badgeSz.Width + badgePadX * 2f : 0f;
            float badgeGap = capsBadge ? 9f * s : 0f;
            float shadowPad = 14f * s;

            float contentW = iconW + iconGap + primarySz.Width
                + (secondary.Length > 0 ? sepGap + sepW + sepGap + secondarySz.Width : 0f)
                + pipsGap + pipsBlockW
                + badgeGap + badgeW;

            int pillW = (int)Math.Ceiling(padX * 2f + contentW);
            int pillH = (int)Math.Round(40f * s);
            int totalW = pillW + (int)Math.Ceiling(shadowPad * 2f);
            int totalH = pillH + (int)Math.Ceiling(shadowPad * 2f);

            Color accent = kind switch
            {
                PillKind.Error => remainingAttempts <= 1
                    ? Color.FromArgb(255, 0xF2, 0x64, 0x6B)
                    : Color.FromArgb(255, 0xE8, 0x72, 0x77),
                PillKind.CapsLock or PillKind.Warning => Color.FromArgb(255, 0xED, 0xB4, 0x58),
                _ => WinTheme.Shade(WinTheme.Accent, 0.28),
            };

            using var bmp = new Bitmap(totalW, totalH, PixelFormat.Format32bppPArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.Clear(Color.Transparent);
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;

                var pillRect = new RectangleF(shadowPad, shadowPad, pillW, pillH);
                float radius = pillH / 2f;

                // 3-pass feathered soft drop shadow for authentic depth over bright or dark wallpapers
                DrawShadowLayer(g, pillRect, radius, 0f, 6f * s, 4f * s, 26);
                DrawShadowLayer(g, pillRect, radius, 0f, 3.5f * s, 2f * s, 44);
                DrawShadowLayer(g, pillRect, radius, 0f, 1.5f * s, 0.5f * s, 62);

                // Obsidian frosted-glass vertical fill
                using (var bgPath = RoundedRect(pillRect, radius))
                using (var bgBrush = new LinearGradientBrush(
                    pillRect,
                    Color.FromArgb(236, 0x1E, 0x22, 0x28),
                    Color.FromArgb(236, 0x14, 0x17, 0x1C),
                    LinearGradientMode.Vertical))
                {
                    g.FillPath(bgBrush, bgPath);
                }

                // Subtle semantic rim border with soft overhead specular bevel
                var borderRect = new RectangleF(pillRect.X + 0.5f, pillRect.Y + 0.5f, pillRect.Width - 1f, pillRect.Height - 1f);
                using (var borderPath = RoundedRect(borderRect, radius - 0.5f))
                using (var borderBrush = new LinearGradientBrush(
                    borderRect,
                    Color.FromArgb(130, accent.R, accent.G, accent.B),
                    Color.FromArgb(62, accent.R, accent.G, accent.B),
                    LinearGradientMode.Vertical))
                using (var borderPen = new Pen(borderBrush, 1.1f))
                {
                    g.DrawPath(borderPen, borderPath);
                }

                // Leading crisp vector icon
                float x = pillRect.X + padX;
                float cy = pillRect.Y + pillH / 2f;
                DrawLeadingIcon(g, kind, x, cy, iconW, accent, s);
                x += iconW + iconGap;

                // Primary message
                using (var primaryBrush = new SolidBrush(Color.FromArgb(248, 0xF4, 0xF6, 0xF9)))
                    g.DrawString(primary, _primaryFont, primaryBrush, x, cy - primarySz.Height / 2f - 0.5f * s, StringFormat.GenericTypographic);
                x += primarySz.Width;

                // Optional secondary message ("3 attempts left" / "Last attempt")
                if (secondary.Length > 0)
                {
                    x += sepGap;
                    using (var sepBrush = new SolidBrush(Color.FromArgb(110, 0xFF, 0xFF, 0xFF)))
                        g.FillEllipse(sepBrush, x, cy - sepW / 2f, sepW, sepW);
                    x += sepW + sepGap;

                    Color secCol = kind == PillKind.Error && remainingAttempts <= 1
                        ? Color.FromArgb(245, 0xF8, 0x9C, 0xA0)
                        : Color.FromArgb(215, 0xB2, 0xBC, 0xC9);
                    using (var secBrush = new SolidBrush(secCol))
                        g.DrawString(secondary, _secondaryFont, secBrush, x, cy - secondarySz.Height / 2f - 0.4f * s, StringFormat.GenericTypographic);
                    x += secondarySz.Width;
                }

                // Visual attempt pips (lit = remaining attempts left, dim = used)
                if (showPips)
                {
                    x += pipsGap;
                    int lit = Math.Clamp(remainingAttempts, 0, maxAttempts);
                    using var litBrush = new SolidBrush(Color.FromArgb(235, accent.R, accent.G, accent.B));
                    using var dimBrush = new SolidBrush(Color.FromArgb(52, 0xFF, 0xFF, 0xFF));
                    for (int i = 0; i < maxAttempts; i++)
                    {
                        float px = x + i * (pipDiameter + pipSpacing);
                        g.FillEllipse(i < lit ? litBrush : dimBrush, px, cy - pipDiameter / 2f, pipDiameter, pipDiameter);
                    }
                    x += pipsBlockW;
                }

                // Inline compact CAPS ON badge (never hides remaining attempts)
                if (capsBadge)
                {
                    x += badgeGap;
                    float bh = 18f * s;
                    var br = new RectangleF(x, cy - bh / 2f, badgeW, bh);
                    using (var bPath = RoundedRect(br, bh / 2f))
                    using (var bFill = new SolidBrush(Color.FromArgb(46, 0xED, 0xB4, 0x58)))
                    using (var bPen = new Pen(Color.FromArgb(110, 0xED, 0xB4, 0x58), 1f))
                    {
                        g.FillPath(bFill, bPath);
                        g.DrawPath(bPen, bPath);
                    }
                    using (var bText = new SolidBrush(Color.FromArgb(248, 0xF6, 0xC8, 0x76)))
                        g.DrawString("CAPS ON", _badgeFont, bText, x + badgePadX, cy - badgeSz.Height / 2f - 0.3f * s, StringFormat.GenericTypographic);
                }
            }

            ReleaseBitmap();
            _hBmp = bmp.GetHbitmap(Color.FromArgb(0));
            _bmpW = totalW;
            _bmpH = totalH;

            var screen = Screen.PrimaryScreen?.Bounds ?? new Rectangle(0, 0, 1920, 1080);
            _baseX = screen.Left + (screen.Width - _bmpW) / 2;
            _baseY = screen.Bottom - _bmpH - (int)Math.Round(34 * s);
        }

        private static void DrawShadowLayer(Graphics g, RectangleF pillRect, float radius, float dx, float dy, float expand, int alpha)
        {
            var r = new RectangleF(pillRect.X - expand + dx, pillRect.Y - expand + dy, pillRect.Width + expand * 2f, pillRect.Height + expand * 2f);
            using var p = RoundedRect(r, radius + expand);
            using var b = new SolidBrush(Color.FromArgb(alpha, 0, 0, 0));
            g.FillPath(b, p);
        }

        private static void DrawLeadingIcon(Graphics g, PillKind kind, float x, float cy, float size, Color accent, float s)
        {
            float cx = x + size / 2f;
            // Subtle soft glow behind indicator
            using (var halo = new SolidBrush(Color.FromArgb(52, accent.R, accent.G, accent.B)))
                g.FillEllipse(halo, cx - size * 0.58f, cy - size * 0.58f, size * 1.16f, size * 1.16f);

            if (kind == PillKind.Error)
            {
                // Crisp minimal vector cross inside a subtle circle
                float r = size * 0.25f;
                using var pen = new Pen(accent, 1.85f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(pen, cx - r, cy - r, cx + r, cy + r);
                g.DrawLine(pen, cx + r, cy - r, cx - r, cy + r);
            }
            else if (kind == PillKind.CapsLock)
            {
                // Crisp minimal upward Caps arrow
                float r = size * 0.26f;
                using var pen = new Pen(accent, 1.75f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
                g.DrawLine(pen, cx - r, cy + 0.5f * s, cx, cy - r);
                g.DrawLine(pen, cx, cy - r, cx + r, cy + 0.5f * s);
                g.DrawLine(pen, cx, cy - r, cx, cy + r * 0.85f);
                g.DrawLine(pen, cx - r * 0.7f, cy + r * 1.15f, cx + r * 0.7f, cy + r * 1.15f);
            }
            else if (kind == PillKind.Warning)
            {
                // Crisp minimal exclamation mark for offline/unavailable fallback notices
                float r = size * 0.28f;
                using var pen = new Pen(accent, 1.9f * s) { StartCap = LineCap.Round, EndCap = LineCap.Round };
                g.DrawLine(pen, cx, cy - r, cx, cy + r * 0.25f);
                using var dot = new SolidBrush(accent);
                float d = 2.1f * s;
                g.FillEllipse(dot, cx - d / 2f, cy + r * 0.72f, d, d);
            }
            else
            {
                // Clean glowing pulse dot for Windows Hello opening / refreshing
                float d = size * 0.52f;
                using var dot = new SolidBrush(accent);
                g.FillEllipse(dot, cx - d / 2f, cy - d / 2f, d, d);
            }
        }

        private static GraphicsPath RoundedRect(RectangleF r, float radius)
        {
            float d = Math.Min(radius * 2f, Math.Min(r.Width, r.Height));
            var path = new GraphicsPath();
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }

        private void BeginHiRes()
        {
            if (!_hiResTimer && Native.timeBeginPeriod(1) == 0) _hiResTimer = true;
        }

        private void EndHiRes()
        {
            if (_hiResTimer) { _hiResTimer = false; try { Native.timeEndPeriod(1); } catch { } }
        }

        private void ReleaseBitmap()
        {
            if (_hBmp != IntPtr.Zero)
            {
                Native.DeleteObject(_hBmp);
                _hBmp = IntPtr.Zero;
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
            BeginHiRes();
            _sw.Restart();
            Push(0, _slidePx, 0);
            _timer.Start();
        }

        private void OnTick(object? sender, EventArgs e)
        {
            if (IsDisposed) return;
            double ms = _sw.Elapsed.TotalMilliseconds;

            if (_forcingFadeOut)
            {
                double t = Math.Clamp((ms - _fadeOutStartMs) / 150.0, 0.0, 1.0);
                double eased = 1.0 - Math.Pow(1.0 - t, 3.0);
                byte a = (byte)Math.Clamp(Math.Round(_fadeOutStartAlpha * (1.0 - eased)), 0, 255);
                int dy = (int)Math.Round(_slidePx * 0.6 * eased);
                Push(0, dy, a);
                if (t >= 1.0) FinishAndClose();
                return;
            }

            double activeEnd = FadeInMs + _holdMs;
            double totalEnd = activeEnd + FadeOutMs;

            if (ms >= totalEnd)
            {
                FinishAndClose();
                return;
            }

            int dx = 0;
            int yOffset = 0;
            byte alpha;

            if (ms < FadeInMs)
            {
                double t = ms / FadeInMs;
                double eased = 1.0 - Math.Pow(1.0 - t, 3.0);
                alpha = (byte)Math.Round(255.0 * eased);
                yOffset = (int)Math.Round(_slidePx * (1.0 - eased));
            }
            else if (ms < activeEnd)
            {
                alpha = 255;
                if (!_shake || ms >= ShakeMs)
                {
                    if (_timer.Interval != 33)
                    {
                        EndHiRes();
                        _timer.Interval = 33;
                    }
                }
            }
            else
            {
                if (_timer.Interval != 8)
                {
                    BeginHiRes();
                    _timer.Interval = 8;
                }
                double t = (ms - activeEnd) / FadeOutMs;
                double eased = t * t * t;
                alpha = (byte)Math.Clamp(Math.Round(255.0 * (1.0 - eased)), 0, 255);
                yOffset = (int)Math.Round(_slidePx * 0.6 * eased);
            }

            if (_shake && ms < ShakeMs)
            {
                double decay = Math.Pow(1.0 - ms / ShakeMs, 1.45);
                dx = (int)Math.Round(Math.Sin(ms / 28.0 * Math.PI) * 7.5 * decay);
            }

            Push(dx, yOffset, alpha);
        }

        private void FinishAndClose()
        {
            _timer.Stop();
            EndHiRes();
            Close();
            Dispose();
            _onDone();
        }

        private void Push(int dx, int dy, byte alpha)
        {
            if (_hBmp == IntPtr.Zero || IsDisposed || !IsHandleCreated) return;
            _lastAlpha = alpha;
            IntPtr screenDc = Native.GetDC(IntPtr.Zero);
            IntPtr memDc = Native.CreateCompatibleDC(screenDc);
            IntPtr oldBmp = IntPtr.Zero;
            try
            {
                oldBmp = Native.SelectObject(memDc, _hBmp);
                var sz = new Native.SIZE { cx = _bmpW, cy = _bmpH };
                var src = new Native.POINT { X = 0, Y = 0 };
                var dst = new Native.POINT { X = _baseX + dx, Y = _baseY + dy };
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
                ReleaseBitmap();
                _primaryFont.Dispose();
                _secondaryFont.Dispose();
                _badgeFont.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
