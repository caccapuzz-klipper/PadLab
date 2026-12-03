// Part of PadLab. Copyright (C) 2026 Murphy605 (original PadLab portions).
// SPDX-License-Identifier: GPL-3.0-only
// See LICENSE.txt and COPYRIGHT.txt; third-party notices remain applicable.

using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using Color = System.Drawing.Color;
using Font = System.Drawing.Font;
using Point = System.Drawing.Point;
using Rectangle = System.Drawing.Rectangle;
using System.Windows.Forms;
using D10MotionControl.Localization;

using PadLab.Presentation;

namespace D10MotionControl.Infrastructure;

public sealed class TrayIconManager : IDisposable
{
    private readonly NotifyIcon _notifyIcon;
    private readonly Icon _brandIcon;
    private readonly ContextMenuStrip _menu;
    private readonly Font _menuFont;
    private Bitmap _openImage;
    private Bitmap _exitImage;
    private readonly ToolStripMenuItem _openItem;
    private readonly ToolStripMenuItem _exitItem;
    private bool _disposed;

    public TrayIconManager(Action openAction, Action exitAction)
    {
        _openItem = new ToolStripMenuItem();
        _exitItem = new ToolStripMenuItem();
        RefreshLocalizedText();
        _openItem.Click += (_, _) => openAction();
        _exitItem.Click += (_, _) => exitAction();

        _brandIcon = new Icon(Path.Combine(AppContext.BaseDirectory, "PadLab.ico"));
        _menuFont = new Font("Microsoft YaHei UI", 9f);
        _openImage = CreateMenuGlyph(false);
        _exitImage = CreateMenuGlyph(true);
        _openItem.Image = _openImage;
        _exitItem.Image = _exitImage;
        _openItem.ForeColor = ThemeColor("TextBrush");
        _exitItem.ForeColor = ThemeColor("DangerBrush");
        _openItem.Padding = _exitItem.Padding = new Padding(8, 7, 12, 7);
        _menu = new ContextMenuStrip { Font = _menuFont, BackColor = ThemeColor("PanelBackground"), Renderer = new PadLabMenuRenderer(), ShowImageMargin = true, ShowCheckMargin = false };
        _menu.HandleCreated += (_, _) =>
        {
            if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            {
                int preference = DwmRoundSmall;
                DwmSetWindowAttribute(_menu.Handle, DwmWindowCornerPreference, ref preference, sizeof(int));
            }
        };
        _menu.Items.Add(_openItem);
        _menu.Items.Add(new ToolStripSeparator());
        _menu.Items.Add(_exitItem);

        _notifyIcon = new NotifyIcon
        {
            Text = "PadLab",
            Icon = _brandIcon,
            ContextMenuStrip = _menu,
            Visible = false
        };
        _notifyIcon.DoubleClick += (_, _) => openAction();
    }

    private static Color ThemeColor(string resource)
    {
        var color = ThemePalette.Brush(resource).Color;
        return Color.FromArgb(color.A, color.R, color.G, color.B);
    }

    public void RefreshTheme()
    {
        _menu.BackColor = ThemeColor("PanelBackground");
        _openItem.ForeColor = ThemeColor("TextBrush");
        _exitItem.ForeColor = ThemeColor("DangerBrush");
        var oldOpen = _openImage;
        var oldExit = _exitImage;
        _openItem.Image = _openImage = CreateMenuGlyph(false);
        _exitItem.Image = _exitImage = CreateMenuGlyph(true);
        oldOpen.Dispose();
        oldExit.Dispose();
        _menu.Invalidate();
    }

    public void RefreshLocalizedText()
    {
        ThrowIfDisposed();
        _openItem.Text = LocalizationService.GetText("Loc.B4.Tray.Open", "打开主界面");
        _exitItem.Text = LocalizationService.GetText("Loc.B4.Tray.Exit", "退出程序");
    }

    /// <summary>Multi-controller: each controller has its own tray icon, named after it.</summary>
    public void SetToolTip(string text)
    {
        _notifyIcon.Text = text.Length > 63 ? text[..63] : text;
    }

    public void Show()
    {
        ThrowIfDisposed();
        _notifyIcon.Visible = true;
    }

    public void Hide()
    {
        if (_disposed)
        {
            return;
        }

        _notifyIcon.Visible = false;
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _notifyIcon.Visible = false;
        _notifyIcon.Dispose();
        _menu.Dispose();
        _openImage.Dispose();
        _exitImage.Dispose();
        _menuFont.Dispose();
        _brandIcon.Dispose();
        _disposed = true;
    }
    private const int DwmWindowCornerPreference = 33;
    private const int DwmRoundSmall = 3;

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    private static Bitmap CreateMenuGlyph(bool exit)
    {
        var bitmap = new Bitmap(20, 20);
        using var graphics = Graphics.FromImage(bitmap);
        graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using var pen = new Pen(exit ? ThemeColor("DangerBrush") : ThemeColor("TextBrush"), 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round };
        if (exit)
        {
            graphics.DrawLines(pen, new[] { new Point(9, 3), new Point(3, 3), new Point(3, 17), new Point(9, 17) });
            graphics.DrawLines(pen, new[] { new Point(12, 6), new Point(17, 10), new Point(12, 14) });
            graphics.DrawLine(pen, 8, 10, 17, 10);
        }
        else
        {
            graphics.DrawRectangle(pen, 3, 3, 14, 10);
            graphics.DrawLine(pen, 10, 13, 10, 17);
            graphics.DrawLine(pen, 6, 17, 14, 17);
        }
        return bitmap;
    }

    private sealed class PadLabMenuRenderer : ToolStripProfessionalRenderer
    {
        public PadLabMenuRenderer() : base(new PadLabMenuColors()) { RoundedEdges = false; }

        protected override void OnRenderMenuItemBackground(ToolStripItemRenderEventArgs e)
        {
            using var brush = new SolidBrush(e.Item.Selected ? ThemeColor("AccentSurfaceBrush") : ThemeColor("PanelBackground"));
            e.Graphics.FillRectangle(brush, new Rectangle(Point.Empty, e.Item.Size));
        }

        protected override void OnRenderImageMargin(ToolStripRenderEventArgs e)
        {
            using var brush = new SolidBrush(ThemeColor("PanelBackground"));
            e.Graphics.FillRectangle(brush, e.AffectedBounds);
        }

        protected override void OnRenderItemText(ToolStripItemTextRenderEventArgs e)
        {
            // DropDownMenu shares a text rectangle computed before item padding.
            // Use the actual row height, as its image layout already does.
            var rect = e.TextRectangle;
            rect.Y = 0;
            rect.Height = e.Item.Height;
            e.TextRectangle = rect;
            e.TextFormat = (e.TextFormat & ~(TextFormatFlags.Top | TextFormatFlags.Bottom))
                | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine;
            base.OnRenderItemText(e);
        }

        protected override void OnRenderSeparator(ToolStripSeparatorRenderEventArgs e)
        {
            using var pen = new Pen(ThemeColor("BorderBrush"));
            int inset = 10;
            int y = e.Item.Height / 2;
            e.Graphics.DrawLine(pen, inset, y, e.Item.Width - inset - 1, y);
        }
    }

    private sealed class PadLabMenuColors : ProfessionalColorTable
    {
        public override Color ToolStripDropDownBackground => ThemeColor("PanelBackground");
        public override Color MenuBorder => ThemeColor("BorderBrush");
        public override Color SeparatorDark => ThemeColor("BorderBrush");
        public override Color SeparatorLight => ThemeColor("PanelBackground");
    }
}
