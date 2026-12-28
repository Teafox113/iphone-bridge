using System.Drawing.Drawing2D;

namespace IPhoneBridge.Windows;

internal sealed record BridgeStyle(string Key, string Name, Color Page, Color Panel, Color Ink, Color Muted,
    Color Line, Color Accent, Color OnAccent, Color Tint, Color Good, Color GoodBg, Color Water, Color Shine)
{
    public bool Pixel => Key == "gba";
    private static Color C(int rgb) => Color.FromArgb(255, Color.FromArgb(rgb));
    public static readonly BridgeStyle[] All =
    [
        new("clean", "清爽原生", C(0xf1f5fb), C(0xffffff), C(0x142749), C(0x526682), C(0xdbe4f1),
            C(0x285dea), C(0xffffff), C(0xedf3ff), C(0x0b7157), C(0xdef6ec), C(0x3377ef), C(0xffb857)),
        new("studio", "深色工作台", C(0x0e141b), C(0x161f29), C(0xf2f6fa), C(0xa5b6c7), C(0x30404f),
            C(0x5ee1c2), C(0x0d2822), C(0x17362f), C(0x69ebc9), C(0x183d35), C(0x10aa8b), C(0xb3fbea)),
        new("warm", "暖白效率", C(0xf5f2eb), C(0xfffdf7), C(0x253b31), C(0x626e60), C(0xe0e1d2),
            C(0x426c4d), C(0xffffff), C(0xe8efdf), C(0x386042), C(0xe4f0da), C(0xda8937), C(0xe2a054)),
        new("gba", "GBA 像素掌機", C(0xabbc94), C(0xc2d1a9), C(0x1b3026), C(0x394e35), C(0x41583c),
            C(0x2e4933), C(0xe5f1c4), C(0xafc698), C(0xe5f1c4), C(0x355434), C(0x7fa45b), C(0x426539))
    ];

    public static GraphicsPath Shape(Rectangle rect, int radius)
    {
        var path = new GraphicsPath();
        var d = Math.Min(radius * 2, Math.Min(rect.Width, rect.Height));
        if (d < 2) { path.AddRectangle(rect); return path; }
        path.AddArc(rect.Left, rect.Top, d, d, 180, 90);
        path.AddArc(rect.Right - d, rect.Top, d, d, 270, 90);
        path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0, 90);
        path.AddArc(rect.Left, rect.Bottom - d, d, d, 90, 90);
        path.CloseFigure();
        return path;
    }

    public static void PaintBox(Graphics g, Rectangle rect, Color fill, int radius, Color? line = null, int weight = 1)
    {
        if (rect.Width < 2 || rect.Height < 2) return;
        rect.Width--;
        rect.Height--;
        using var shape = Shape(rect, radius);
        using var brush = new SolidBrush(fill);
        g.FillPath(brush, shape);
        if (!line.HasValue) return;
        using var pen = new Pen(line.Value, weight) { Alignment = PenAlignment.Inset };
        g.DrawPath(pen, shape);
    }
}

internal sealed class BridgePanel : Panel
{
    public BridgePanel() => DoubleBuffered = ResizeRedraw = true;
    internal BridgeStyle StyleSet = BridgeStyle.All[0];
    protected override void OnPaint(PaintEventArgs e)
    {
        var theme = StyleSet;
        e.Graphics.SmoothingMode = theme.Pixel ? SmoothingMode.None : SmoothingMode.AntiAlias;
        BridgeStyle.PaintBox(e.Graphics, ClientRectangle, theme.Panel,
            theme.Pixel ? 0 : LogicalToDeviceUnits(19), theme.Line, theme.Pixel ? 2 : 1);
        base.OnPaint(e);
    }
}

internal enum ActionStyle { Plain, Subtle, Primary, Theme, Switch }

internal sealed class BridgeButton : Button
{
    internal BridgeStyle StyleSet = BridgeStyle.All[0];
    internal BridgeStyle? Swatch;
    internal ActionStyle Kind;
    internal bool Active;
    private bool _hover;
    private bool _down;

    public BridgeButton()
    {
        SetStyle(ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Cursor = Cursors.Hand;
        FlatStyle = FlatStyle.Flat;
        FlatAppearance.BorderSize = 0;
        UseVisualStyleBackColor = false;
        UseMnemonic = false;
    }
    protected override void OnMouseEnter(EventArgs e) { base.OnMouseEnter(e); _hover = true; Invalidate(); }
    protected override void OnMouseLeave(EventArgs e) { base.OnMouseLeave(e); _hover = _down = false; Invalidate(); }
    protected override void OnMouseDown(MouseEventArgs e) { base.OnMouseDown(e); _down = true; Invalidate(); }
    protected override void OnMouseUp(MouseEventArgs e) { base.OnMouseUp(e); _down = false; Invalidate(); }

    protected override void OnPaint(PaintEventArgs e)
    {
        int U(int n) => LogicalToDeviceUnits(n);
        var t = StyleSet;
        var g = e.Graphics;
        g.Clear(BackColor);
        g.SmoothingMode = t.Pixel ? SmoothingMode.None : SmoothingMode.AntiAlias;
        var bounds = Rectangle.Inflate(ClientRectangle, -1, -1);
        var ink = t.Accent;
        var radius = t.Pixel ? 0 : U(10);
        if (Kind == ActionStyle.Theme && Swatch is { } swatch)
        {
            var inset = U(4);
            if (Active) BridgeStyle.PaintBox(g, bounds, BackColor, radius, t.Accent, U(2));
            bounds.Inflate(-inset, -inset);
            BridgeStyle.PaintBox(g, bounds, swatch.Panel, swatch.Pixel ? 0 : U(6), _hover ? swatch.Accent : swatch.Line);
            ink = swatch.Accent;
        }
        else if (Kind == ActionStyle.Switch)
        {
            var track = new Rectangle(bounds.Right - U(51), (Height - U(28)) / 2, U(50), U(28));
            var trackColor = Active ? t.Good : t.Muted;
            if (t.Pixel && Active) trackColor = t.Accent;
            BridgeStyle.PaintBox(g, track, trackColor, t.Pixel ? 0 : U(14));
            var knob = new Rectangle(Active ? track.Right - U(25) : track.Left + U(3), track.Y + U(3), U(22), U(22));
            BridgeStyle.PaintBox(g, knob, t.Key == "studio" && Active ? t.Panel : Color.White, t.Pixel ? 0 : U(11));
            bounds.Width -= U(58);
            ink = _hover ? t.Accent : t.Ink;
        }
        else
        {
            var fill = Kind switch
            {
                ActionStyle.Primary => t.Accent,
                ActionStyle.Subtle => t.Tint,
                _ => BackColor
            };
            if (Kind == ActionStyle.Primary) ink = t.OnAccent;
            if (_hover && Enabled)
            {
                var amount = _down ? 0.17 : 0.08;
                fill = Color.FromArgb((int)(fill.R + (ink.R - fill.R) * amount),
                    (int)(fill.G + (ink.G - fill.G) * amount), (int)(fill.B + (ink.B - fill.B) * amount));
            }
            BridgeStyle.PaintBox(g, bounds, fill, radius, t.Pixel && Kind != ActionStyle.Plain ? t.Line : null);
        }
        TextRenderer.DrawText(g, Text, Font, bounds, Enabled ? ink : t.Muted, TextFormatFlags.HorizontalCenter |
            TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix);
        if (Focused && ShowFocusCues)
            ControlPaint.DrawFocusRectangle(g, Rectangle.Inflate(ClientRectangle, -2, -2), ink, BackColor);
    }
}
