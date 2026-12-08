using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using WinTimer = System.Windows.Forms.Timer;

namespace DeckPad;

/// <summary>A clickable picture of the deck: 6 screen keys, 3 plain buttons, a big knob and two small ones.</summary>
internal sealed class DeckView : Control
{
    readonly float s;
    readonly WinTimer flashTimer = new WinTimer { Interval = 400 };
    DeckControl selected = DeckControl.Key1;
    DeckControl? hover, flash;

    /// <summary>(key index 0-5, pixel size) -> picture. The caller owns the bitmap.</summary>
    public Func<int, int, Bitmap> KeyArt;
    public Func<DeckControl, string> Caption;
    public event Action<DeckControl> ControlClicked;

    public DeckView(float scale)
    {
        s = scale;
        SetStyle(ControlStyles.AllPaintingInWmPaint | ControlStyles.UserPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
        Size = new Size(S(470), S(300));
        Cursor = Cursors.Hand;
        flashTimer.Tick += (_, __) => { flashTimer.Stop(); flash = null; Invalidate(); };
    }

    int S(float v) => (int)Math.Round(v * s);

    public int KeyPixels => S(72);

    public DeckControl Selected
    {
        get => selected;
        set { selected = value; Invalidate(); }
    }

    public void Flash(DeckControl c)
    {
        flash = c;
        flashTimer.Stop();
        flashTimer.Start();
        Invalidate();
    }

    Rectangle KeyRect(int i) => new Rectangle(S(28 + (i % 3) * 84), S(30 + (i / 3) * 84), S(72), S(72));
    Rectangle ButtonRect(int b) => new Rectangle(S(36 + b * 84), S(204), S(56), S(20));
    Rectangle ButtonCaption(int b) => new Rectangle(S(22 + b * 84), S(228), S(84), S(34));
    Rectangle KnobRect(int k) => k switch
    {
        0 => new Rectangle(S(320), S(30), S(104), S(104)),
        1 => new Rectangle(S(308), S(176), S(52), S(52)),
        _ => new Rectangle(S(384), S(176), S(52), S(52)),
    };
    Rectangle KnobCaption(int k) => k switch
    {
        0 => new Rectangle(S(302), S(138), S(140), S(20)),
        1 => new Rectangle(S(294), S(232), S(80), S(34)),
        _ => new Rectangle(S(370), S(232), S(80), S(34)),
    };

    Rectangle Area(DeckControl c)
    {
        int i = (int)c;
        if (i <= 5) return KeyRect(i);
        if (i <= 8) return ButtonRect(i - 6);
        return KnobRect(i - 9);
    }

    DeckControl? HitTest(Point p)
    {
        for (int i = 0; i < 12; i++)
        {
            var c = (DeckControl)i;
            var r = Area(c);
            if (i >= 9)
            {
                float cx = r.X + r.Width / 2f, cy = r.Y + r.Height / 2f, rad = r.Width / 2f + S(4);
                if ((p.X - cx) * (p.X - cx) + (p.Y - cy) * (p.Y - cy) <= rad * rad) return c;
            }
            else if (Rectangle.Inflate(r, S(4), S(6)).Contains(p)) return c;
        }
        return null;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        var h = HitTest(e.Location);
        if (h != hover) { hover = h; Invalidate(); }
        Cursor = h != null ? Cursors.Hand : Cursors.Default;
    }

    protected override void OnMouseLeave(EventArgs e) { hover = null; Invalidate(); }

    protected override void OnMouseClick(MouseEventArgs e)
    {
        var h = HitTest(e.Location);
        if (h != null) ControlClicked?.Invoke(h.Value);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.Clear(Parent?.BackColor ?? SystemColors.Window);

        var body = new Rectangle(S(6), S(6), S(458), S(288));
        using (var path = Round(body, S(22)))
        using (var fill = new SolidBrush(Color.FromArgb(28, 28, 30)))
        using (var pen = new Pen(Color.FromArgb(80, 80, 84), Math.Max(1, S(1))))
        {
            g.FillPath(fill, path);
            g.DrawPath(pen, path);
        }

        using var captionFont = new Font("Segoe UI", 8.25f);
        var captionColor = Color.FromArgb(205, 205, 210);
        const TextFormatFlags captionFlags = TextFormatFlags.HorizontalCenter | TextFormatFlags.Top | TextFormatFlags.WordBreak | TextFormatFlags.EndEllipsis;

        for (int i = 0; i < 6; i++)
        {
            var r = KeyRect(i);
            var art = KeyArt?.Invoke(i, r.Width);   // cached by the caller; not disposed here
            if (art != null) g.DrawImage(art, r);
            else using (var b = new SolidBrush(Color.FromArgb(40, 40, 40))) g.FillRectangle(b, r);
            Outline(g, (DeckControl)i, r, ellipse: false);
        }

        for (int b = 0; b < 3; b++)
        {
            var r = ButtonRect(b);
            using (var path = Round(r, S(6)))
            using (var fill = new SolidBrush(Color.FromArgb(58, 58, 62)))
                g.FillPath(fill, path);
            Outline(g, DeckControl.ButtonLeft + b, r, ellipse: false);
            TextRenderer.DrawText(g, Caption?.Invoke(DeckControl.ButtonLeft + b) ?? "", captionFont, ButtonCaption(b), captionColor, captionFlags);
        }

        for (int k = 0; k < 3; k++)
        {
            var r = KnobRect(k);
            using (var outer = new SolidBrush(Color.FromArgb(50, 50, 54))) g.FillEllipse(outer, r);
            var inner = Rectangle.Inflate(r, -r.Width / 7, -r.Height / 7);
            using (var fill = new LinearGradientBrush(inner, Color.FromArgb(78, 78, 84), Color.FromArgb(36, 36, 40), 60f)) g.FillEllipse(fill, inner);
            using (var tick = new Pen(Color.FromArgb(170, 170, 175), Math.Max(1.5f, S(2))))
                g.DrawLine(tick, r.X + r.Width / 2f, inner.Y + S(3), r.X + r.Width / 2f, inner.Y + inner.Height * 0.28f);
            Outline(g, DeckControl.KnobBig + k, r, ellipse: true);
            TextRenderer.DrawText(g, Caption?.Invoke(DeckControl.KnobBig + k) ?? "", captionFont, KnobCaption(k), captionColor, captionFlags);
        }
    }

    void Outline(Graphics g, DeckControl c, Rectangle r, bool ellipse)
    {
        Color color;
        float width;
        if (flash == c) { color = Color.FromArgb(255, 193, 7); width = 3; }
        else if (selected == c) { color = Color.FromArgb(64, 156, 255); width = 3; }
        else if (hover == c) { color = Color.FromArgb(160, 160, 165); width = 2; }
        else return;
        using var pen = new Pen(color, S(width));
        var rr = Rectangle.Inflate(r, S(3), S(3));
        if (ellipse) g.DrawEllipse(pen, rr);
        else using (var path = Round(rr, S(8))) g.DrawPath(pen, path);
    }

    static GraphicsPath Round(Rectangle r, int radius)
    {
        int d = Math.Max(2, radius * 2);
        var p = new GraphicsPath();
        p.AddArc(r.X, r.Y, d, d, 180, 90);
        p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
        p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
        p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
        p.CloseFigure();
        return p;
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) flashTimer.Dispose();
        base.Dispose(disposing);
    }
}
