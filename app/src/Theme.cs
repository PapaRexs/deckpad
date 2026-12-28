using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DeckPad;

/// <summary>
/// Light or dark colours for DeckPad's windows and tray menu. Saved as Config.DarkMode: "system" (same as Windows),
/// "on" or "off". Light is the look the windows were built with; dark recolours them. Windows' own pop-ups
/// (questions, Open and Save, the colour picker) keep Windows' look.
/// </summary>
internal static class Theme
{
    public static (string Id, string Name)[] Choices => new[] { ("system", Names.Of("System", "Same as Windows")), ("on", "On"), ("off", "Off") };

    public static bool Dark { get; private set; }

    public static Color Back => Dark ? Color.FromArgb(32, 32, 32) : SystemColors.Window;
    public static Color Bar => Dark ? Color.FromArgb(43, 43, 43) : Color.FromArgb(243, 243, 243);
    public static Color Text => Dark ? Color.FromArgb(235, 235, 235) : SystemColors.ControlText;
    public static Color HelpText => Dark ? Color.FromArgb(165, 165, 165) : SystemColors.GrayText;
    public static Color Good => Dark ? Color.FromArgb(129, 199, 132) : Color.FromArgb(46, 125, 50);
    public static Color Bad => Dark ? Color.FromArgb(255, 138, 101) : Color.FromArgb(191, 54, 12);

    // Dark only.
    static readonly Color Field = Color.FromArgb(52, 52, 52), Raised = Color.FromArgb(60, 60, 60),
        Hover = Color.FromArgb(74, 74, 74), Pressed = Color.FromArgb(88, 88, 88), Edge = Color.FromArgb(100, 100, 100);
    public static readonly Color Frame = Color.FromArgb(78, 78, 78);
    /// <summary>The frame Windows draws round a dark text box (measured on Windows 11).</summary>
    static readonly Color BoxEdge = Color.FromArgb(155, 155, 155);

    /// <summary>Works out light or dark from the saved choice. True when that changed.</summary>
    public static bool Choose(string choice)
    {
        bool dark = choice == "on" || (choice != "off" && WindowsIsDark());
        if (dark == Dark) return false;
        Dark = dark;
        return true;
    }

    static bool WindowsIsDark()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return k?.GetValue("AppsUseLightTheme") is int v && v == 0;
        }
        catch { return false; }
    }

    // ---- Parts with a colour of their own ------------------------------------------------

    enum Role { Help, Bar, Own, Typing, Page }
    static readonly object Yes = new object();
    static readonly ConditionalWeakTable<Control, object> roles = new ConditionalWeakTable<Control, object>();

    /// <summary>Gray help text.</summary>
    public static T AsHelp<T>(T c) where T : Control => Mark(c, Role.Help);
    /// <summary>The strip along the bottom of the window.</summary>
    public static T AsBar<T>(T c) where T : Control => Mark(c, Role.Bar);
    /// <summary>Colours set by the code (colour squares, symbol buttons): left alone.</summary>
    public static T AsOwn<T>(T c) where T : Control => Mark(c, Role.Own);
    /// <summary>A read-only box that should still look like a box you type in.</summary>
    public static T AsTyping<T>(T c) where T : Control => Mark(c, Role.Typing);
    /// <summary>A window that is white in light mode (other windows keep Windows' gray).</summary>
    public static T AsPage<T>(T c) where T : Control => Mark(c, Role.Page);

    static T Mark<T>(T c, Role role) where T : Control
    {
        roles.Remove(c);
        roles.Add(c, role);
        Colour(c);
        return c;
    }

    static Role? RoleOf(Control c) => roles.TryGetValue(c, out var r) ? (Role)r : (Role?)null;

    // ---- Colouring -----------------------------------------------------------------------

    static readonly ConditionalWeakTable<Control, object> watched = new ConditionalWeakTable<Control, object>();

    /// <summary>Colours this part of a window and everything in it, now and whatever is added to it later.</summary>
    public static void Follow(Control root)
    {
        Apply(root);
        Watch(root);
    }

    /// <summary>Colours this part of a window and everything in it again (after a switch between light and dark).</summary>
    public static void Apply(Control c)
    {
        Colour(c);
        NativeLook(c);
        foreach (Control child in c.Controls) Apply(child);
    }

    static void Watch(Control c)
    {
        if (!watched.TryGetValue(c, out _))
        {
            watched.Add(c, Yes);
            c.ControlAdded += (_, e) => { Apply(e.Control); Watch(e.Control); };
            c.HandleCreated += (_, __) => NativeLook(c);
        }
        foreach (Control child in c.Controls) Watch(child);
    }

    /// <summary>Labels and panels take the colours of what they sit on, so only these need setting.</summary>
    static void Colour(Control c)
    {
        var role = RoleOf(c);
        switch (role)
        {
            case Role.Own: return;
            case Role.Help: c.ForeColor = HelpText; return;
            case Role.Bar: c.BackColor = Bar; return;
            case Role.Page: c.BackColor = Back; c.ForeColor = Text; return;
        }
        switch (c)
        {
            case Form f when Dark:
                f.BackColor = Back;
                f.ForeColor = Text;
                break;
            case Form f:
                f.ResetBackColor();
                f.ResetForeColor();
                break;
            case Button b when Dark:
                b.FlatStyle = FlatStyle.Flat;
                b.BackColor = Raised;
                b.ForeColor = Text;
                b.FlatAppearance.BorderColor = Edge;
                b.FlatAppearance.MouseOverBackColor = Hover;
                b.FlatAppearance.MouseDownBackColor = Pressed;
                break;
            case Button b:
                b.FlatStyle = FlatStyle.Standard;
                b.ResetBackColor();
                b.ResetForeColor();
                b.UseVisualStyleBackColor = true;
                b.FlatAppearance.BorderColor = Color.Empty;
                b.FlatAppearance.MouseOverBackColor = Color.Empty;
                b.FlatAppearance.MouseDownBackColor = Color.Empty;
                break;
            case TextBox or ComboBox or NumericUpDown:
                if (Dark) { c.BackColor = Field; c.ForeColor = Text; }
                else
                {
                    if (role == Role.Typing) c.BackColor = SystemColors.Window;   // read-only boxes are gray otherwise
                    else c.ResetBackColor();
                    c.ResetForeColor();
                }
                if (c is NumericUpDown n) Spinner(n);
                break;
            case GroupBox g:
                // A group box draws its title in the theme's colour unless one is set.
                if (Dark) g.ForeColor = Text; else g.ResetForeColor();
                break;
        }
    }

    // ---- Parts Windows draws itself --------------------------------------------------------

    static readonly ConditionalWeakTable<Control, object> nativeDark = new ConditionalWeakTable<Control, object>();

    /// <summary>Title bar, scroll bars and drop-down lists: Windows draws these, so Windows is asked for its dark look.</summary>
    static void NativeLook(Control c)
    {
        if (!c.IsHandleCreated) return;
        if (c is Form f)
        {
            TitleBar(f);
            return;
        }
        string dark = c switch
        {
            ComboBox => "DarkMode_CFD",
            TextBox t when t.Multiline => "DarkMode_Explorer",   // its scroll bar
            TextBox => "DarkMode_CFD",                           // a dim border instead of a bright one
            ScrollableControl s when s.AutoScroll => "DarkMode_Explorer",
            _ => null,
        };
        if (dark == null) return;
        try
        {
            if (Dark)
            {
                Native.SetWindowTheme(c.Handle, dark, null);
                nativeDark.Remove(c);
                nativeDark.Add(c, Yes);
            }
            else if (nativeDark.TryGetValue(c, out _))
            {
                Native.SetWindowTheme(c.Handle, null, null);   // back to the normal look
                nativeDark.Remove(c);
            }
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    static void TitleBar(Form f)
    {
        int on = Dark ? 1 : 0;
        try
        {
            // 20 = DWMWA_USE_IMMERSIVE_DARK_MODE (Windows 10 2004 and later); 19 on the 2019 builds of Windows 10.
            if (Native.DwmSetWindowAttribute(f.Handle, 20, ref on, sizeof(int)) != 0 &&
                Native.DwmSetWindowAttribute(f.Handle, 19, ref on, sizeof(int)) != 0) return;
            // Redraw the frame now rather than at the next click into the window.
            const uint NOSIZE = 0x1, NOMOVE = 0x2, NOZORDER = 0x4, NOACTIVATE = 0x10, FRAMECHANGED = 0x20;
            Native.SetWindowPos(f.Handle, IntPtr.Zero, 0, 0, 0, 0, NOSIZE | NOMOVE | NOZORDER | NOACTIVATE | FRAMECHANGED);
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { }
    }

    // ---- Number box arrows -------------------------------------------------------------------

    static readonly ConditionalWeakTable<Control, object> spinners = new ConditionalWeakTable<Control, object>();

    /// <summary>
    /// WinForms draws a number box's up/down arrows in the light theme whatever the colours. Their Paint event runs
    /// after that drawing, so in dark mode the arrows are drawn again on top. (The frame: see NumberBox.)
    /// </summary>
    static void Spinner(NumericUpDown n)
    {
        var arrows = n.Controls.Cast<Control>().FirstOrDefault(x => x.GetType().Name == "UpDownButtons");
        if (arrows == null) return;
        if (!spinners.TryGetValue(arrows, out _))
        {
            spinners.Add(arrows, Yes);
            arrows.Paint += PaintArrows;
            arrows.MouseMove += (_, __) => arrows.Invalidate();
            arrows.MouseLeave += (_, __) => arrows.Invalidate();
            arrows.MouseDown += (_, __) => arrows.Invalidate();
            arrows.MouseUp += (_, __) => arrows.Invalidate();
        }
        n.Invalidate();
        arrows.Invalidate();
    }

    /// <summary>The dim dark-mode frame, over the light one: an outer line, then the box's own colour inside it.</summary>
    public static void DrawBoxEdge(Graphics g, Rectangle r, Color inside, int insideWidth)
    {
        using (var pen = new Pen(BoxEdge)) g.DrawRectangle(pen, r.X, r.Y, r.Width - 1, r.Height - 1);
        using (var pen = new Pen(inside))
            for (int i = 1; i <= insideWidth; i++) g.DrawRectangle(pen, r.X + i, r.Y + i, r.Width - 1 - 2 * i, r.Height - 1 - 2 * i);
    }

    static void PaintArrows(object sender, PaintEventArgs e)
    {
        if (!Dark) return;
        var c = (Control)sender;
        var all = c.ClientRectangle;
        int half = all.Height / 2;
        var p = c.PointToClient(Cursor.Position);
        bool inside = all.Contains(p), down = inside && (Control.MouseButtons & MouseButtons.Left) != 0;
        var g = e.Graphics;
        g.SmoothingMode = SmoothingMode.AntiAlias;
        foreach (var (part, up) in new[] { (new Rectangle(0, 0, all.Width, half), true), (new Rectangle(0, half, all.Width, all.Height - half), false) })
        {
            var fill = inside && part.Contains(p) ? (down ? Pressed : Hover) : Raised;
            using (var b = new SolidBrush(fill)) g.FillRectangle(b, part);
            float cx = part.X + part.Width / 2f, cy = part.Y + part.Height / 2f, w = Math.Max(2.5f, part.Width / 5f), h = w * 0.6f;
            var tri = up
                ? new[] { new PointF(cx - w, cy + h), new PointF(cx + w, cy + h), new PointF(cx, cy - h) }
                : new[] { new PointF(cx - w, cy - h), new PointF(cx + w, cy - h), new PointF(cx, cy + h) };
            using (var b = new SolidBrush(c.Enabled ? Text : HelpText)) g.FillPolygon(b, tri);
        }
        using (var line = new Pen(Back)) g.DrawLine(line, 0, half, all.Width, half);
    }

    // ---- Tray menu ---------------------------------------------------------------------------

    public static void Menu(ContextMenuStrip m)
    {
        if (Dark) m.Renderer = new ToolStripProfessionalRenderer(new DarkMenu()) { RoundedEdges = false };
        else m.RenderMode = ToolStripRenderMode.ManagerRenderMode;
        foreach (ToolStripItem i in m.Items)
        {
            if (Dark) i.ForeColor = Text;
            else i.ResetForeColor();
        }
    }

    sealed class DarkMenu : ProfessionalColorTable
    {
        static readonly Color Back = Color.FromArgb(43, 43, 43), Hot = Color.FromArgb(66, 66, 66), Line = Color.FromArgb(85, 85, 85);
        public override Color ToolStripDropDownBackground => Back;
        public override Color ImageMarginGradientBegin => Back;
        public override Color ImageMarginGradientMiddle => Back;
        public override Color ImageMarginGradientEnd => Back;
        public override Color MenuBorder => Line;
        public override Color MenuItemBorder => Hot;
        public override Color MenuItemSelected => Hot;
        public override Color MenuItemSelectedGradientBegin => Hot;
        public override Color MenuItemSelectedGradientEnd => Hot;
        public override Color MenuItemPressedGradientBegin => Hot;
        public override Color MenuItemPressedGradientEnd => Hot;
        public override Color SeparatorDark => Line;
        public override Color SeparatorLight => Back;
    }
}

/// <summary>
/// A text box with several lines. Its scroll bar is only dark in Windows' Explorer dark look, which draws a bright
/// frame, so in dark mode the frame is drawn again, dim.
/// </summary>
internal sealed class LinesBox : TextBox
{
    protected override void WndProc(ref Message m)
    {
        base.WndProc(ref m);
        if (m.Msg != 0x0085 /* WM_NCPAINT */ || !Theme.Dark || !IsHandleCreated) return;
        IntPtr dc = Native.GetWindowDC(Handle);
        if (dc == IntPtr.Zero) return;
        try
        {
            using var g = Graphics.FromHdc(dc);
            Theme.DrawBoxEdge(g, new Rectangle(0, 0, Width, Height), BackColor, 1);   // the frame is 2 pixels: line + fill
        }
        finally { Native.ReleaseDC(Handle, dc); }
    }
}

/// <summary>A number box whose frame follows dark mode. WinForms draws the frame after the Paint event, so it is redrawn here.</summary>
internal sealed class NumberBox : NumericUpDown
{
    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        if (Theme.Dark && BorderStyle != BorderStyle.None) Theme.DrawBoxEdge(e.Graphics, ClientRectangle, BackColor, 0);
    }
}

/// <summary>
/// A drop-down list that is quick to make. Windows fits an ordinary one to its items again after every single item it
/// takes in, which was most of the time it took to show a knob's settings. This one is fitted once, when it opens.
/// </summary>
internal sealed class PickBox : ComboBox
{
    const int WM_SETREDRAW = 0x000B, MostShown = 30;   // Windows opens an ordinary list to 30 items at most, too

    public PickBox()
    {
        DropDownStyle = ComboBoxStyle.DropDownList;
        IntegralHeight = false;
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        Native.SendMessage(Handle, WM_SETREDRAW, IntPtr.Zero, IntPtr.Zero);
        base.OnHandleCreated(e);   // adds the items
        Native.SendMessage(Handle, WM_SETREDRAW, (IntPtr)1, IntPtr.Zero);
    }

    protected override void OnDropDown(EventArgs e)
    {
        DropDownHeight = ItemHeight * Math.Max(1, Math.Min(Items.Count, MostShown)) + 2;
        base.OnDropDown(e);
    }
}

/// <summary>Puts off all layout inside a control while many parts of it change, and does it once at the end.</summary>
internal static class LayoutPause
{
    public static void Begin(Control c)
    {
        c.SuspendLayout();
        foreach (Control child in c.Controls) if (child.Controls.Count > 0) Begin(child);
    }

    public static void End(Control c)
    {
        foreach (Control child in c.Controls) if (child.Controls.Count > 0) End(child);
        c.ResumeLayout(false);
        c.PerformLayout();
    }
}

/// <summary>A group box whose frame follows dark mode. The Windows theme draws a bright frame on a dark window.</summary>
internal sealed class TitledBox : GroupBox
{
    protected override void OnPaint(PaintEventArgs e)
    {
        if (!Theme.Dark) { base.OnPaint(e); return; }
        var g = e.Graphics;
        const TextFormatFlags flags = TextFormatFlags.SingleLine | TextFormatFlags.NoPadding;
        var size = TextRenderer.MeasureText(g, Text, Font, Size.Empty, flags);
        int top = Font.Height / 2, pad = Math.Max(2, Font.Height / 5), x = Font.Height / 2;
        using (var pen = new Pen(Theme.Frame)) g.DrawRectangle(pen, 0, top, Width - 1, Height - top - 1);
        var title = new Rectangle(x, 0, size.Width + 2 * pad, Font.Height);
        using (var b = new SolidBrush(BackColor)) g.FillRectangle(b, title);
        TextRenderer.DrawText(g, Text, Font, new Point(x + pad, 0), Enabled ? ForeColor : Theme.HelpText, flags);
    }
}
