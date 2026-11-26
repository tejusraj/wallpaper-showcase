using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Reflection;
using System.Windows.Forms;
using WallpaperShowcase.Core;

namespace WallpaperShowcase.UI;

/// <summary>
/// Zero-WPF system tray icon with a native Windows 11 dark/light styled context menu
/// (DWM rounded corners, Segoe UI Variable Text, accent hover highlight).
/// </summary>
public sealed class TrayIcon : IDisposable
{
    private readonly DaemonApp _app;
    private readonly NotifyIcon _icon;
    private readonly Font _menuFont = new("Segoe UI Variable Text", 9.5f, FontStyle.Regular, GraphicsUnit.Point);
    private readonly Font _boldFont = new("Segoe UI Variable Text", 9.5f, FontStyle.Bold, GraphicsUnit.Point);

    public TrayIcon(DaemonApp app)
    {
        _app = app;
        _icon = new NotifyIcon
        {
            Icon = LoadIcon(),
            Visible = true,
        };
        _icon.MouseUp += (_, e) =>
        {
            if (e.Button == MouseButtons.Right) ShowMenu();
            else if (e.Button == MouseButtons.Left) _app.OpenSettings();
        };
        Refresh();
    }

    private static Icon LoadIcon()
    {
        using var s = Assembly.GetExecutingAssembly().GetManifestResourceStream("app.ico");
        var size = SystemInformation.SmallIconSize;
        return s != null ? new Icon(s, size) : SystemIcons.Application;
    }

    public void Refresh()
    {
        string state = _app.Idle.StatusText;
        if (string.IsNullOrEmpty(state))
        {
            if (!_app.Settings.HasPassword) state = "Set a password to enable";
            else if (_app.Idle.PausedByUser || !_app.Settings.AutoLockEnabled) state = "Auto-start off";
            else state = $"Auto-starts after {_app.Settings.IdleMinutes} min idle";
        }
        var text = "Wallpaper Showcase\n" + state;
        _icon.Text = text.Length > 127 ? text[..127] : text;
    }

    public void ShowHint(string title, string text)
    {
        _icon.BalloonTipTitle = title;
        _icon.BalloonTipText = text;
        _icon.ShowBalloonTip(4000);
    }

    private void ShowMenu()
    {
        bool dark = WinTheme.ShellIsDark;
        var menu = new ContextMenuStrip
        {
            ShowImageMargin = false,
            Font = _menuFont,
            Renderer = new Win11MenuRenderer(dark),
            BackColor = dark ? Color.FromArgb(0x2C, 0x2C, 0x2C) : Color.FromArgb(0xF9, 0xF9, 0xF9),
            ForeColor = dark ? Color.White : Color.FromArgb(0x1A, 0x1A, 0x1A),
            Padding = new Padding(4, 5, 4, 5),
        };

        menu.HandleCreated += (_, _) => WinTheme.ApplyWindowChrome(menu.Handle, useShellDark: true);

        ToolStripMenuItem MakeItem(string text, Action onClick, bool enabled = true, bool bold = false, string? shortcut = null)
        {
            var item = new ToolStripMenuItem(text)
            {
                Enabled = enabled,
                Font = bold ? _boldFont : _menuFont,
                ForeColor = dark ? Color.White : Color.FromArgb(0x1A, 0x1A, 0x1A),
                ShortcutKeyDisplayString = shortcut ?? "",
                Padding = new Padding(6, 4, 6, 4),
            };
            item.Click += (_, _) => onClick();
            return item;
        }

        menu.Items.Add(MakeItem("Start showcase now", () => _app.StartShowcaseSoon(),
            enabled: _app.Settings.HasPassword, bold: true, shortcut: _app.Settings.ShowcaseHotkey.ToString()));
        menu.Items.Add(new ToolStripSeparator());

        bool autoEnabled = _app.Settings.AutoLockEnabled && _app.Settings.HasPassword;
        bool currentlyPaused = _app.Idle.PausedByUser || _app.Idle.IsTimedPauseActive;

        if (currentlyPaused)
        {
            string label = _app.Idle.StatusText.StartsWith("Paused", StringComparison.Ordinal)
                ? $"Resume auto-start ({_app.Idle.StatusText})"
                : "Resume auto-start";
            menu.Items.Add(MakeItem(label, () => { _app.Idle.ResumeAutoStart(); Refresh(); }, enabled: autoEnabled));
        }
        else
        {
            menu.Items.Add(MakeItem("Pause for 30 minutes", () => { _app.Idle.PauseFor(TimeSpan.FromMinutes(30)); Refresh(); }, enabled: autoEnabled));
            menu.Items.Add(MakeItem("Pause for 1 hour", () => { _app.Idle.PauseFor(TimeSpan.FromHours(1)); Refresh(); }, enabled: autoEnabled));
            menu.Items.Add(MakeItem("Pause until resumed", () => { _app.Idle.PausedByUser = true; Refresh(); }, enabled: autoEnabled));
        }

        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(MakeItem("Settings…", () => _app.OpenSettings()));
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add(MakeItem("Exit", () => _app.ExitApp()));

        menu.Closed += (_, _) =>
        {
            menu.Dispose();
            _app.ScheduleMemoryTrim(400);
        };

        // Ensure menu dismisses cleanly when clicking outside.
        Interop.Native.SetForegroundWindow(_app.MessageWindowHandle);
        menu.Show(Cursor.Position);
    }

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
        _menuFont.Dispose();
        _boldFont.Dispose();
    }

    private sealed class Win11MenuRenderer : ToolStripProfessionalRenderer
    {
        private readonly bool _dark;
        private readonly Color _bg;
        private readonly Color _hover;
        private readonly Color _border;
        private readonly Color _sep;
        private readonly Color _disabled;

        public Win11MenuRenderer(bool dark)
        {
            _dark = dark;
            _bg = dark ? Color.FromArgb(0x2C, 0x2C, 0x2C) : Color.FromArgb(0xF9, 0xF9, 0xF9);
            _hover = dark ? Color.FromArgb(0x3D, 0x3D, 0x3D) : Color.FromArgb(0xEC, 0xEC, 0xEC);
            _border = dark ? Color.FromArgb(0x46, 0x46, 0x46) : Color.FromArgb(0xDC, 0xDC, 0xDC);
            _sep = dark ? Color.FromArgb(0x42, 0x42, 0x42) : Color.FromArgb(0xE4, 0xE4, 0xE4);
            _disabled = dark ? Color.FromArgb(0x88, 0x88, 0x88) : Color.FromArgb(0x9A, 0x9A, 0x9A);
        }

        protected override void OnRenderToolStripBackground(ToolStripRenderEventArgs e)
        {
            using var b = new SolidBrush(_bg);
            e.Graphics.FillRectangle(b, e.AffectedBounds);
        }

        protected override void OnRenderToolStripBorder(ToolStripRenderEventArgs e)
        {
            using var p = new Pen(_border, 1);
            e.Graphics.DrawRectangle(p, 0, 0, e.AffectedBounds.Width - 1, e.AffectedBounds.Height - 1);
        }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            if (!e.Item.Selected || !e.Item.Enabled) return;
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new Rectangle(4, 1, e.Item.Width - 8, e.Item.Height - 2);
            using var path = RoundedRect(r, 5);
            using var b = new SolidBrush(_hover);
            g.FillPath(b, path);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            e.TextColor = e.Item.Enabled ? (_dark ? Color.White : Color.FromArgb(0x1A, 0x1A, 0x1A)) : _disabled;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            int y = e.Item.Height / 2;
            using var p = new Pen(_sep, 1);
            e.Graphics.DrawLine(p, 10, y, e.Item.Width - 10, y);
        }

        private static GraphicsPath RoundedRect(Rectangle r, int radius)
        {
            int d = radius * 2;
            var path = new GraphicsPath();
            path.AddArc(r.Left, r.Top, d, d, 180, 90);
            path.AddArc(r.Right - d, r.Top, d, d, 270, 90);
            path.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            path.AddArc(r.Left, r.Bottom - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
