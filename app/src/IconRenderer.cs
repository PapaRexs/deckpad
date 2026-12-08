using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Globalization;
using System.IO;

namespace DeckPad;

internal static class Colors
{
    public static Color Parse(string hex, Color fallback)
    {
        if (string.IsNullOrWhiteSpace(hex)) return fallback;
        string h = hex.Trim().TrimStart('#');
        if (h.Length == 6 && int.TryParse(h, NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v))
            return Color.FromArgb((v >> 16) & 255, (v >> 8) & 255, v & 255);
        return fallback;
    }

    public static string Hex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";
}

/// <summary>Draws a key's picture: a symbol or image, an optional label, on a coloured background.</summary>
internal static class IconRenderer
{
    public static Bitmap Render(IconSpec spec, int size, bool alert = false)
    {
        var bmp = new Bitmap(size, size, PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        g.SmoothingMode = SmoothingMode.AntiAlias;
        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
        g.PixelOffsetMode = PixelOffsetMode.HighQuality;
        g.TextRenderingHint = TextRenderingHint.AntiAlias;

        Color back = alert ? Color.FromArgb(183, 28, 28) : Colors.Parse(spec?.Back, Color.FromArgb(32, 32, 32));
        Color fore = Colors.Parse(spec?.Fore, Color.White);
        g.Clear(back);
        if (spec == null) return bmp;

        string label = (spec.Label ?? "").Trim();
        if (alert) label = "Muted";
        using Image picture = LoadImage(spec.Image);
        char glyph = Symbols.Get(spec.Symbol);
        float pad = size * 0.08f;

        if (picture != null || glyph != '\0')
        {
            float labelH = label.Length > 0 ? size * 0.27f : 0f;
            var art = new RectangleF(pad, pad, size - 2 * pad, size - 2 * pad - labelH);
            if (picture != null) DrawFit(g, picture, art);
            else DrawGlyph(g, glyph, art, fore);
            if (label.Length > 0)
                DrawText(g, label, new RectangleF(1, size - labelH - pad * 0.6f, size - 2, labelH), fore, labelH * 0.78f, singleLine: true);
        }
        else if (label.Length > 0)
        {
            DrawText(g, label, new RectangleF(pad * 0.5f, pad * 0.5f, size - pad, size - pad), fore, size * 0.24f, singleLine: false);
        }
        return bmp;
    }

    static Image LoadImage(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        try
        {
            string path = Path.Combine(Store.IconsDir, Path.GetFileName(name));
            if (!File.Exists(path)) return null;
            using var fs = File.OpenRead(path);
            using var img = Image.FromStream(fs);
            return new Bitmap(img);   // copy, so the file is not kept locked
        }
        catch { return null; }
    }

    static void DrawFit(Graphics g, Image img, RectangleF box)
    {
        float scale = Math.Min(box.Width / img.Width, box.Height / img.Height);
        float w = img.Width * scale, h = img.Height * scale;
        g.DrawImage(img, box.X + (box.Width - w) / 2, box.Y + (box.Height - h) / 2, w, h);
    }

    static void DrawGlyph(Graphics g, char glyph, RectangleF box, Color color)
    {
        float em = Math.Min(box.Width, box.Height) * 0.86f;
        using var font = new Font(Symbols.FontName, Math.Max(4f, em), GraphicsUnit.Pixel);
        using var brush = new SolidBrush(color);
        using var fmt = new StringFormat(StringFormat.GenericTypographic) { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center };
        g.DrawString(glyph.ToString(), font, brush, box, fmt);
    }

    static void DrawText(Graphics g, string text, RectangleF box, Color color, float startPx, bool singleLine)
    {
        using var brush = new SolidBrush(color);
        using var fmt = new StringFormat
        {
            Alignment = StringAlignment.Center,
            LineAlignment = StringAlignment.Center,
            Trimming = StringTrimming.EllipsisCharacter,
            FormatFlags = singleLine ? StringFormatFlags.NoWrap : 0,
        };
        for (float px = Math.Max(7f, startPx); ; px -= 0.5f)
        {
            using var font = new Font("Segoe UI Semibold", px, FontStyle.Regular, GraphicsUnit.Pixel);
            var need = singleLine ? g.MeasureString(text, font, new PointF(0, 0), fmt) : g.MeasureString(text, font, (int)box.Width, fmt);
            if ((need.Width <= box.Width + 0.5f && need.Height <= box.Height + 0.5f) || px <= 7f)
            {
                g.DrawString(text, font, brush, box, fmt);
                return;
            }
        }
    }
}
