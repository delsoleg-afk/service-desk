// SPDX-License-Identifier: MPL-2.0

using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal static class CleanerTheme
{
    private static bool HighContrast { get { return SystemInformation.HighContrast; } }
    private static readonly float UiScale = ReadScale();
    internal static Color Window { get { return HighContrast ? SystemColors.Control : Color.FromArgb(245, 247, 250); } }
    internal static Color Surface { get { return HighContrast ? SystemColors.Window : Color.White; } }
    internal static Color Hover { get { return HighContrast ? SystemColors.ControlLight : Color.FromArgb(233, 236, 241); } }
    internal static Color Line { get { return HighContrast ? SystemColors.WindowText : Color.FromArgb(125, 144, 162); } }
    internal static Color Text { get { return HighContrast ? SystemColors.ControlText : Color.FromArgb(18, 51, 84); } }
    internal static Color Muted { get { return HighContrast ? Text : Color.FromArgb(72, 97, 124); } }
    internal static Color Accent { get { return HighContrast ? SystemColors.Highlight : Color.FromArgb(7, 92, 136); } }
    internal static Color Sky { get { return HighContrast ? SystemColors.Highlight : Color.FromArgb(21, 166, 240); } }
    private static Color PaleBlue { get { return Color.FromArgb(189, 230, 251); } }
    internal static Color Ink { get { return SystemColors.HighlightText; } }
    internal static Color Workspace { get { return Window; } }
    internal static Color QuietSurface { get { return HighContrast ? Surface : Blend(PaleBlue, Surface, 0.57f); } }
    internal static Color SectionBorder { get { return HighContrast ? Line : Color.FromArgb(222, 228, 238); } }
    internal static Color Paper { get { return Surface; } }
    internal static Color PaperText { get { return HighContrast ? SystemColors.WindowText : Text; } }
    internal static readonly Font Body = SystemFonts.MessageBoxFont;
    internal static readonly Font Small = Body;
    internal static readonly Font Semibold = new Font(Body, FontStyle.Bold);
    internal static readonly Font CardTitle = new Font(Body.FontFamily, Body.SizeInPoints + 1F,
        FontStyle.Bold, GraphicsUnit.Point, Body.GdiCharSet);
    internal static readonly Font Heading = new Font(Body.FontFamily, Body.SizeInPoints + 4F,
        FontStyle.Bold, GraphicsUnit.Point, Body.GdiCharSet);
    internal static readonly Font ProductHeading = new Font(Body.FontFamily, Body.SizeInPoints + 11F,
        FontStyle.Bold, GraphicsUnit.Point, Body.GdiCharSet);
    internal static readonly Font FeatureTitle = new Font(Body.FontFamily, Body.SizeInPoints + 1F,
        FontStyle.Bold, GraphicsUnit.Point, Body.GdiCharSet);
    private static readonly Font MainActionTitle = new Font(Body.FontFamily, Body.SizeInPoints + 3F,
        FontStyle.Bold, GraphicsUnit.Point, Body.GdiCharSet);
    private static readonly Icon AppIcon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);

    internal static void Apply(Form window)
    {
        window.BackColor = Window;
        window.ForeColor = Text;
        window.Font = Body;
        window.Icon = AppIcon;
        window.HandleCreated += (sender, args) =>
        {
            int dark = 0;
            if (DwmSetWindowAttribute(window.Handle, 20, ref dark, sizeof(int)) < 0)
                DwmSetWindowAttribute(window.Handle, 19, ref dark, sizeof(int));
        };
    }

    private static float ReadScale()
    {
        using (var graphics = Graphics.FromHwnd(IntPtr.Zero)) return graphics.DpiX / 96f;
    }

    internal static int Scale(int value) { return (int)Math.Round(value * UiScale); }

    internal static void StyleData(Control control)
    {
        if (!(control is TextBoxBase) && !(control is ListView) && !(control is ComboBox) && !(control is ListBox)) return;
        control.BackColor = Paper;
        control.ForeColor = PaperText;
    }

    internal static void StyleHomeAction(Button button, bool main = false, bool primary = false)
    {
        button.Font = main ? MainActionTitle : FeatureTitle;
        if (HighContrast) return;
        Color blue = Accent;
        Color border = Blend(Sky, Text, 0.36f);
        button.FlatStyle = FlatStyle.Flat;
        button.UseVisualStyleBackColor = false;
        button.BackColor = primary ? blue : Surface;
        button.ForeColor = primary ? Color.White : Text;
        button.FlatAppearance.BorderSize = main ? 2 : 1;
        button.FlatAppearance.BorderColor = primary ? blue : border;
        button.FlatAppearance.MouseOverBackColor = Blend(button.BackColor, primary ? Text : Sky, 0.12f);
        button.FlatAppearance.MouseDownBackColor = Blend(button.BackColor, primary ? Color.Black : border, 0.24f);
    }

    internal static void StyleToolNavigation(TabControl navigation)
    {
        navigation.DrawMode = TabDrawMode.OwnerDrawFixed;
        navigation.ItemSize = new Size(0, Scale(32));
        navigation.Font = Semibold;
        navigation.DrawItem += (sender, args) =>
        {
            bool selected = (args.State & DrawItemState.Selected) != 0;
            bool highContrast = HighContrast;
            Color background = highContrast && selected ? SystemColors.Highlight
                : selected ? QuietSurface : Window;
            Color foreground = highContrast && selected ? SystemColors.HighlightText
                : selected ? Accent : Muted;
            using (var panel = new SolidBrush(Window))
            using (var fill = new SolidBrush(background))
            {
                args.Graphics.FillRectangle(panel, args.Bounds);
                var chip = Rectangle.Inflate(args.Bounds, -Scale(2), -Scale(3));
                if (chip.Width < 4 || chip.Height < 4) return;
                if (highContrast) args.Graphics.FillRectangle(fill, chip);
                else
                {
                    args.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
                    using (var outline = Rounded(chip, Scale(7))) args.Graphics.FillPath(fill, outline);
                    if (selected)
                        using (var mark = new SolidBrush(Sky))
                            args.Graphics.FillRectangle(mark, chip.Left + Scale(8), chip.Bottom - Scale(2), chip.Width - Scale(16), Scale(2));
                }
                TextRenderer.DrawText(args.Graphics, navigation.TabPages[args.Index].Text, Semibold, chip, foreground,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPrefix | TextFormatFlags.SingleLine);
                if ((args.State & DrawItemState.Focus) != 0)
                    ControlPaint.DrawFocusRectangle(args.Graphics, Rectangle.Inflate(chip, -3, -2), foreground, background);
            }
        };
        navigation.SelectedIndexChanged += (sender, args) => navigation.Invalidate();
    }

    internal static GraphicsPath Rounded(RectangleF rect, float radius)
    {
        radius = Math.Min(radius, Math.Min(rect.Width, rect.Height) / 2);
        float d = radius * 2;
        var path = new GraphicsPath();
        path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    internal static Color Blend(Color start, Color end, float fraction)
    {
        return Color.FromArgb(
            (int)(start.R + (end.R - start.R) * fraction),
            (int)(start.G + (end.G - start.G) * fraction),
            (int)(start.B + (end.B - start.B) * fraction));
    }

    [DllImport("dwmapi.dll", ExactSpelling = true)]
    private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
}

internal sealed class CleanerFeaturePanel : TableLayoutPanel
{
    internal CleanerFeaturePanel()
    {
        BackColor = CleanerTheme.Surface;
        ColumnCount = RowCount = 1;
        ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        RowStyles.Add(new RowStyle(SizeType.AutoSize));
        SetStyle(ControlStyles.ResizeRedraw | ControlStyles.OptimizedDoubleBuffer, true);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        if (SystemInformation.HighContrast || Width < 4 || Height < 4)
        {
            base.OnPaintBackground(e);
            return;
        }
        e.Graphics.Clear(Parent == null ? CleanerTheme.Workspace : Parent.BackColor);
        e.Graphics.SmoothingMode = SmoothingMode.AntiAlias;
        using (var outline = CleanerTheme.Rounded(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), CleanerTheme.Scale(14)))
        using (var fill = new LinearGradientBrush(ClientRectangle, CleanerTheme.Surface, CleanerTheme.QuietSurface, 20f))
        using (var border = new Pen(CleanerTheme.SectionBorder))
        {
            e.Graphics.FillPath(fill, outline);
            e.Graphics.DrawPath(border, outline);
        }
    }
}

internal enum CleanerIcon { None, Spark, Energy, Folder, Browser, Performance, Shield, Download, Disk, Registry, Uninstall, Network, Lock, Clock, Phone }

internal sealed class CleanerButton : Button
{
    private const TextFormatFlags WrappedText = TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix;
    private readonly bool tile, singleLineLabel;
    private readonly CleanerIcon icon;
    private readonly string description;
    private bool hovered, pressed;

    internal CleanerButton(string text, bool primary = false, CleanerIcon icon = CleanerIcon.None,
        string description = null, bool singleLineLabel = false)
    {
        this.icon = icon;
        this.description = description;
        this.singleLineLabel = singleLineLabel;
        tile = description != null;
        Text = Locale.Text(text);
        UseMnemonic = false;
        AccessibleDescription = description;
        Font = CleanerTheme.Body;
        FlatStyle = tile ? FlatStyle.Flat : FlatStyle.System;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = !tile;
        AutoSize = !tile;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        BackColor = CleanerTheme.Surface;
        ForeColor = CleanerTheme.Text;
        TextAlign = ContentAlignment.MiddleCenter;
        Padding = new Padding(12, 3, 12, 3);
        MinimumSize = new Size(primary ? 132 : 78, primary ? 36 : 32);
        Margin = new Padding(0, 0, 7, 6);
        if (tile)
        {
            Cursor = Cursors.Hand;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint |
                ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        }
    }

    private void SetHover(bool value)
    {
        hovered = value;
        if (tile) Invalidate();
    }

    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); SetHover(true); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); pressed = false; SetHover(false); }
    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        pressed = e.Button == MouseButtons.Left;
        Invalidate();
    }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); pressed = false; Invalidate(); }
    protected override void OnGotFocus(EventArgs e) { base.OnGotFocus(e); Invalidate(); }
    protected override void OnLostFocus(EventArgs e) { base.OnLostFocus(e); Invalidate(); }

    protected override Size DefaultSize { get { return new Size(100, 32); } }

    public override Size GetPreferredSize(Size proposedSize)
    {
        if (tile)
        {
            int width = proposedSize.Width > 1 ? proposedSize.Width : Width;
            return new Size(width, TileHeightForWidth(width));
        }
        int reserve = Padding.Horizontal + (FlatStyle == FlatStyle.Flat
            ? 2 * FlatAppearance.BorderSize + CleanerTheme.Scale(10) : 0);
        Size singleLine = TextRenderer.MeasureText(Text, Font, Size.Empty,
            TextFormatFlags.SingleLine | TextFormatFlags.HidePrefix);
        int naturalWidth = singleLine.Width + reserve;
        if (singleLineLabel)
            return new Size(Math.Max(MinimumSize.Width, naturalWidth + CleanerTheme.Scale(4)),
                Math.Max(MinimumSize.Height, singleLine.Height + CleanerTheme.Scale(16)));
        int widthLimit = MaximumSize.Width > 0 ? MaximumSize.Width : naturalWidth;
        int actualWidth = Math.Max(MinimumSize.Width, Math.Min(naturalWidth, widthLimit));
        int height = TextRenderer.MeasureText(Text, Font, new Size(Math.Max(1, actualWidth - reserve), int.MaxValue),
            TextFormatFlags.WordBreak | TextFormatFlags.HidePrefix).Height + CleanerTheme.Scale(16);
        return new Size(actualWidth, Math.Max(MinimumSize.Height, height));
    }

    internal int TileHeightForWidth(int width)
    {
        int textWidth = TileTextWidth(width);
        int title = MeasureLine(Text, CleanerTheme.CardTitle, textWidth);
        int details = MeasureLine(description, CleanerTheme.Small, textWidth);
        return Math.Max(CleanerTheme.Scale(45), title + details + CleanerTheme.Scale(3)) + CleanerTheme.Scale(18);
    }

    private static int TileTextWidth(int width)
    {
        return Math.Max(1, width - CleanerTheme.Scale(15) - CleanerTheme.Scale(45) -
            CleanerTheme.Scale(12) - CleanerTheme.Scale(33));
    }

    private static int MeasureLine(string text, Font font, int width)
    {
        return TextRenderer.MeasureText(text, font, new Size(width, int.MaxValue), WrappedText).Height;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        if (!tile)
        {
            base.OnPaint(e);
            return;
        }
        if (Width < 5 || Height < 5) return;
        var g = e.Graphics;
        bool active = Enabled && (hovered || pressed || Focused);
        Color background = active && !SystemInformation.HighContrast ? CleanerTheme.QuietSurface : CleanerTheme.Surface;
        if (!SystemInformation.HighContrast) g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var fill = new SolidBrush(background))
        using (var border = new Pen(active ? CleanerTheme.Accent : CleanerTheme.SectionBorder))
        {
            if (SystemInformation.HighContrast)
            {
                g.FillRectangle(fill, ClientRectangle);
                g.DrawRectangle(border, 0, 0, Width - 1, Height - 1);
            }
            else
            {
                g.Clear(Parent == null ? CleanerTheme.Workspace : Parent.BackColor);
                using (var outline = CleanerTheme.Rounded(new RectangleF(0.5f, 0.5f, Width - 1f, Height - 1f), Pixels(g, 12)))
                {
                    g.FillPath(fill, outline);
                    g.DrawPath(border, outline);
                }
            }
        }
        Color foreground = Enabled ? CleanerTheme.Text : CleanerTheme.Muted;
        PaintTile(g, foreground);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -4, -4), foreground, background);
    }

    private void PaintTile(Graphics g, Color foreground)
    {
        int badgeSize = Math.Min(Pixels(g, 45), Height - Pixels(g, 18));
        int badgeX = Pixels(g, 15);
        int badgeY = (Height - badgeSize) / 2;
        Color accent = SystemInformation.HighContrast ? CleanerTheme.Text : CleanerTheme.Accent;
        PaintIconBadge(g, icon, new Rectangle(badgeX, badgeY, badgeSize, badgeSize));
        int x = badgeX + badgeSize + Pixels(g, 12);
        int width = TileTextWidth(Width);
        int titleHeight = MeasureLine(Text, CleanerTheme.CardTitle, width);
        int descriptionHeight = MeasureLine(description, CleanerTheme.Small, width);
        int textGap = Pixels(g, 3);
        int blockTop = Math.Max(Pixels(g, 6), (Height - titleHeight - textGap - descriptionHeight) / 2);
        TextRenderer.DrawText(g, Text, CleanerTheme.CardTitle, new Rectangle(x, blockTop, width, titleHeight), foreground, WrappedText);
        TextRenderer.DrawText(g, description, CleanerTheme.Small,
            new Rectangle(x, blockTop + titleHeight + textGap, width, descriptionHeight), CleanerTheme.Muted, WrappedText);
        using (var pen = new Pen(accent, 1.6f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
        {
            float arrowX = Width - Pixels(g, 20);
            float middle = Height / 2f;
            g.DrawLines(pen, new[] { new PointF(arrowX - 3, middle - 4), new PointF(arrowX + 1, middle), new PointF(arrowX - 3, middle + 4) });
        }
    }

    private static int Pixels(Graphics g, int size)
    {
        return (int)Math.Round(size * g.DpiX / 96f);
    }

    internal static void PaintIconBadge(Graphics g, CleanerIcon type, Rectangle badge)
    {
        if (badge.Width < 5 || badge.Height < 5) return;
        bool highContrast = SystemInformation.HighContrast;
        Color ink = CleanerTheme.Accent;
        if (highContrast) ink = SystemColors.WindowText;
        else
        {
            switch (type)
            {
                case CleanerIcon.Energy: ink = Color.FromArgb(132, 78, 16); break;
                case CleanerIcon.Folder: case CleanerIcon.Disk: case CleanerIcon.Clock:
                    ink = Color.FromArgb(55, 66, 144); break;
                case CleanerIcon.Performance: case CleanerIcon.Network: case CleanerIcon.Phone:
                    ink = Color.FromArgb(19, 105, 97); break;
                case CleanerIcon.Registry: case CleanerIcon.Uninstall: ink = Color.FromArgb(118, 64, 119); break;
            }
        }
        g.SmoothingMode = SmoothingMode.AntiAlias;
        using (var outline = CleanerTheme.Rounded(badge, Pixels(g, 9)))
        using (var fill = new SolidBrush(highContrast ? SystemColors.Window : CleanerTheme.Blend(ink, Color.White, 0.88f)))
            g.FillPath(fill, outline);
        int size = Math.Min(Pixels(g, 24), Math.Min(badge.Width, badge.Height) * 3 / 5);
        DrawIcon(g, type == CleanerIcon.None ? CleanerIcon.Spark : type,
            badge.Left + (badge.Width - size) / 2, badge.Top + (badge.Height - size) / 2, size, ink);
    }

    private static void DrawIcon(Graphics g, CleanerIcon type, int x, int y, int size, Color tint)
    {
        GraphicsState state = g.Save();
        g.TranslateTransform(x, y);
        g.ScaleTransform(size / 24f, size / 24f);
        using (var p = new Pen(tint, 1.7f) { StartCap = LineCap.Round, EndCap = LineCap.Round, LineJoin = LineJoin.Round })
        {
            switch (type)
            {
                case CleanerIcon.Spark:
                    g.DrawPolygon(p, new[] { new Point(12, 2), new Point(15, 9), new Point(22, 12),
                        new Point(15, 15), new Point(12, 22), new Point(9, 15), new Point(2, 12), new Point(9, 9) });
                    break;
                case CleanerIcon.Energy:
                    g.DrawPolygon(p, new[] { new Point(13, 2), new Point(4, 14), new Point(11, 14),
                        new Point(10, 22), new Point(20, 10), new Point(13, 10) });
                    break;
                case CleanerIcon.Folder:
                    g.DrawPolygon(p, new[] { new Point(2, 6), new Point(10, 6), new Point(12, 9),
                        new Point(22, 9), new Point(21, 20), new Point(2, 20) });
                    g.DrawLine(p, 14, 14, 18, 14);
                    break;
                case CleanerIcon.Browser:
                    g.DrawEllipse(p, 2, 2, 20, 20);
                    g.DrawEllipse(p, 8, 2, 8, 20);
                    g.DrawLine(p, 3, 12, 21, 12);
                    break;
                case CleanerIcon.Performance:
                    g.DrawLines(p, new[] { new Point(3, 4), new Point(3, 20), new Point(22, 20) });
                    g.DrawLines(p, new[] { new Point(6, 15), new Point(10, 11), new Point(14, 14), new Point(21, 6) });
                    break;
                case CleanerIcon.Shield:
                    g.DrawPolygon(p, new[] { new Point(12, 2), new Point(21, 6), new Point(20, 13),
                        new Point(17, 18), new Point(12, 22), new Point(7, 18), new Point(4, 13), new Point(3, 6) });
                    g.DrawLines(p, new[] { new Point(8, 12), new Point(11, 15), new Point(16, 9) });
                    break;
                case CleanerIcon.Download:
                    g.DrawLines(p, new[] { new Point(3, 15), new Point(3, 21), new Point(21, 21), new Point(21, 15) });
                    g.DrawLine(p, 12, 3, 12, 15);
                    g.DrawLines(p, new[] { new Point(8, 11), new Point(12, 15), new Point(16, 11) });
                    break;
                case CleanerIcon.Disk:
                    g.DrawRectangle(p, 3, 6, 18, 13);
                    g.DrawLine(p, 3, 14, 21, 14);
                    g.DrawLine(p, 16, 16, 18, 16);
                    break;
                case CleanerIcon.Registry:
                    g.DrawRectangle(p, 3, 12, 7, 7);
                    g.DrawRectangle(p, 12, 12, 7, 7);
                    g.DrawRectangle(p, 12, 3, 7, 7);
                    break;
                case CleanerIcon.Uninstall:
                    g.DrawRectangle(p, 3, 5, 18, 15);
                    g.DrawLine(p, 3, 9, 21, 9);
                    g.DrawLine(p, 9, 14, 15, 14);
                    break;
                case CleanerIcon.Network:
                    g.DrawLines(p, new[] { new Point(5, 15), new Point(12, 6), new Point(19, 15) });
                    g.DrawLine(p, 7, 17, 17, 17);
                    g.DrawEllipse(p, 9, 2, 6, 6);
                    g.DrawEllipse(p, 2, 14, 6, 6);
                    g.DrawEllipse(p, 16, 14, 6, 6);
                    break;
                case CleanerIcon.Lock:
                    g.DrawArc(p, 7, 3, 10, 12, 180, 180);
                    g.DrawRectangle(p, 5, 9, 14, 12);
                    g.DrawLine(p, 12, 13, 12, 17);
                    break;
                case CleanerIcon.Clock:
                    g.DrawEllipse(p, 2, 2, 20, 20);
                    g.DrawLines(p, new[] { new Point(12, 6), new Point(12, 12), new Point(16, 14) });
                    break;
                case CleanerIcon.Phone:
                    g.DrawRectangle(p, 6, 2, 12, 20);
                    g.DrawLine(p, 10, 18, 14, 18);
                    break;
            }
        }
        g.Restore(state);
    }

}
