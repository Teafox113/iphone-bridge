using System.Drawing.Drawing2D;

namespace IPhoneBridge.Windows;

// The glass is drawn on an integer grid so the small animation stays crisp at any DPI.
internal sealed class TransferTube : Control
{
    private readonly System.Windows.Forms.Timer _timer = new() { Interval = 85 };
    private BridgeStyle _theme = BridgeStyle.All[0];
    private int _frame;
    private int? _percent;
    private bool _running;
    private bool _moving;

    public TransferTube()
    {
        DoubleBuffered = ResizeRedraw = true;
        AccessibleName = "接收進度";
        AccessibleRole = AccessibleRole.Graphic;
        _timer.Tick += (_, _) => { _frame = (_frame + 1) % 10080; Invalidate(); };
    }

    internal void Display(BridgeStyle theme, bool running, int? percent, bool moving)
    {
        _theme = theme;
        _running = running;
        _moving = moving;
        _percent = percent;
        BackColor = theme.Pixel ? Color.FromArgb(32, 49, 37) : theme.Tint;
        AccessibleDescription = percent is { } value ? $"{value}%" : running ? "等待檔案" : "尚未接收";
        UpdateMotion();
        Invalidate();
    }

    internal void UpdateMotion()
    {
        _timer.Enabled = Visible && SystemInformation.IsMenuAnimationEnabled &&
            FindForm()?.WindowState != FormWindowState.Minimized && (_running || _moving) && _percent != 100;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.None;
        var t = _theme;
        var unit = Math.Max(1, Math.Min(Width / 29, Height / 36));
        var left = (Width - 29 * unit) / 2;
        var top = (Height - 36 * unit) / 2;
        void Pixel(Color c, int x, int y, int w = 1, int h = 1)
        {
            using var brush = new SolidBrush(c);
            g.FillRectangle(brush, left + unit * x, top + unit * y, w * unit, h * unit);
        }
        void Spark(int x, int y, Color color)
        {
            Pixel(color, x, y - 1, 1, 3);
            Pixel(color, x - 1, y, 3);
        }
        var ink = t.Pixel ? Color.FromArgb(191, 218, 148) : t.Key == "studio" ? t.Accent : t.Ink;
        var liquid = t.Water;
        var rim = t.Pixel ? Color.FromArgb(42, 67, 45) : t.Key == "studio" ? t.Line : t.Panel;
        var shine = t.Pixel ? t.OnAccent : Color.White;
        var pale = t.Key switch
        {
            "studio" => Color.FromArgb(96, 243, 202),
            "warm" => Color.FromArgb(255, 202, 96),
            "gba" => Color.FromArgb(179, 213, 119),
            _ => Color.FromArgb(128, 212, 255)
        };
        Pixel(t.Line, 7, 33, 15);
        Pixel(t.Line, 9, 34, 11);
        // The tube lip, body, foot and graduated scale.
        Pixel(ink, 7, 8, 15, 4);
        Pixel(ink, 9, 12, 11, 17);
        Pixel(ink, 10, 29, 9, 2);
        Pixel(ink, 12, 31, 5);
        Pixel(rim, 8, 9, 13, 2);
        Pixel(rim, 10, 11, 9, 18);
        Pixel(rim, 11, 29, 7);
        Pixel(rim, 12, 30, 5);
        var percent = _percent ?? 0;
        var level = percent == 100 ? 11 : 31 - Math.Clamp((int)Math.Ceiling(percent * .19), 0, 19);
        if (percent > 0)
        {
            for (var y = level; y <= 30; y++)
            {
                int edge = y == 30 ? 12 : y == 29 ? 11 : 10;
                Pixel(y == level ? pale : liquid, edge, y, 29 - 2 * edge);
            }
            if (level < 25) Pixel(shine, 16, 26 - _frame / 3 % (26 - level));
        }
        Pixel(shine, 11, 13, 1, 5);
        for (int y = 13; y <= 25; y += 3)
            Pixel(ink, y % 2 == 0 ? 17 : 16, y, y % 2 == 0 ? 2 : 3);

        if (_moving && percent < 100)
        {
            int phase = _frame % 10;
            int drop = (int)((level - 2) * Math.Pow(phase / 9d, 2));
            if (phase < 9)
            {
                Pixel(pale, 14, drop, 1, 2);
                Pixel(liquid, 13, drop + 2, 3, 2);
                Pixel(shine, 13, drop + 2);
                Pixel(pale, 14, drop + 4);
            }
            else
            {
                Pixel(pale, 11, level - 2);
                Pixel(pale, 16, level - 3);
                Pixel(shine, 12, level, 5);
            }
        }
        else if (percent == 100)
        {
            for (int i = 0; i < 3; i++) Pixel(t.Good, 10 + i, 3 + i, 2, 2);
            for (int i = 0; i < 6; i++) Pixel(t.Good, 13 + i, 5 - i, 2, 2);
            Spark(3, 17, t.Pixel ? pale : t.Shine);
            Spark(25, 22, t.Pixel ? pale : t.Accent);
        }
        else
        {
            Pixel(pale, 14, 0, 1, 2);
            Pixel(liquid, 13, 2, 3, 4);
            Pixel(liquid, 12, 3, 5, 2);
            Pixel(shine, 13, 3);
            Pixel(pale, 14, 6);
            if (_running)
            {
                // Tiny falling bit streams frame the glass while the phone is pairing.
                for (var i = 0; i < 4; i++)
                {
                    int x = i < 2 ? 1 + i * 4 : 22 + (i - 2) * 4;
                    int y = (_frame * (1 + i % 2) + i * 13) % 32;
                    var c = i % 2 == 0 ? t.Water : t.Pixel ? pale : t.Accent;
                    if ((_frame / 7 + i) % 2 == 0)
                    {
                        Pixel(c, x, y, 3); Pixel(c, x, y + 1, 1, 3);
                        Pixel(c, x + 2, y + 1, 1, 3); Pixel(c, x, y + 4, 3);
                    }
                    else { Pixel(c, x + 1, y, 1, 5); Pixel(c, x, y + 1); Pixel(c, x, y + 4, 3); }
                }
            }
        }
        if (!_running || _moving) { Spark(4, 8, t.Pixel ? pale : t.Shine); Spark(25, 15, t.Pixel ? pale : t.Shine); }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _timer.Dispose();
        base.Dispose(disposing);
    }
}
