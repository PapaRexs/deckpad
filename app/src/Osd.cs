using System;
using System.Drawing;
using System.Windows.Forms;
using WinTimer = System.Windows.Forms.Timer;

namespace DeckPad;

/// <summary>A short message near the bottom of the screen, like the Windows volume popup. Never takes focus.</summary>
internal sealed class Osd : Form
{
    readonly WinTimer hideTimer = new WinTimer { Interval = 1600 };
    string text = "";

    public Osd()
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.FromArgb(32, 32, 34);
        ForeColor = Color.White;
        Font = new Font("Segoe UI Semibold", 12.5f);
        hideTimer.Tick += (_, __) => { hideTimer.Stop(); Hide(); };
    }

    protected override bool ShowWithoutActivation => true;

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x08000000 /* NOACTIVATE */ | 0x00000080 /* TOOLWINDOW */ | 0x00000008 /* TOPMOST */ | 0x00000020 /* TRANSPARENT */;
            return cp;
        }
    }

    public void ShowText(string message)
    {
        text = message ?? "";
        var size = TextRenderer.MeasureText(text, Font);
        int padX = Font.Height, padY = Font.Height / 2;
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Size = new Size(size.Width + 2 * padX, size.Height + 2 * padY);
        Location = new Point(area.Left + (area.Width - Width) / 2, area.Bottom - Height - area.Height / 10);
        if (!Visible) Show();
        Invalidate();
        hideTimer.Stop();
        hideTimer.Start();
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        using (var pen = new Pen(Color.FromArgb(90, 90, 96))) e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        TextRenderer.DrawText(e.Graphics, text, Font, ClientRectangle, ForeColor,
            TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.SingleLine);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) hideTimer.Dispose();
        base.Dispose(disposing);
    }
}
