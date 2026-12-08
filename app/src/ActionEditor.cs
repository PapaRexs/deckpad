using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace DeckPad;

/// <summary>Lets the user pick what one input does. Edits the bound ActionSpec in place.</summary>
internal sealed class ActionEditor : UserControl
{
    readonly IActionHost host;
    readonly float s;
    readonly ComboBox typeBox;
    readonly FlowLayoutPanel body;
    readonly Button tryButton;
    readonly FlowLayoutPanel stepRow;   // knob turns only: how much one click does
    readonly NumericUpDown stepBox;
    readonly Label stepUnit;
    ActionSpec spec;
    bool loading;

    public event EventHandler Changed;

    /// <param name="turn">True for a knob turn: shows "Each click: [n]" for actions that have an amount.</param>
    public ActionEditor(IActionHost host, float scale, bool turn = false)
    {
        this.host = host;
        s = scale;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = Padding.Empty;

        var col = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty, Location = Point.Empty,
        };
        typeBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(320), MaxDropDownItems = 12 };
        foreach (var t in Actions.Types) typeBox.Items.Add(t.Name);
        typeBox.SelectedIndexChanged += OnTypeChanged;

        body = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, S(4), 0, 0),
        };
        tryButton = new Button { Text = "Try it now", AutoSize = true, Margin = new Padding(0, S(6), 0, 0) };
        tryButton.Click += (_, __) =>
        {
            try { Actions.Run(spec, host); }
            catch (Exception ex) { MessageBox.Show(FindForm(), "That didn't work:\n\n" + ex.Message, "DeckPad", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        col.Controls.Add(typeBox);
        col.Controls.Add(body);
        if (turn)
        {
            stepRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, S(6), 0, 0) };
            stepBox = new NumericUpDown { Minimum = 1, Maximum = 20, Value = 1, Width = S(56) };
            stepUnit = new Label { AutoSize = true, Margin = new Padding(S(4), S(4), 0, 0) };
            stepBox.ValueChanged += (_, __) =>
            {
                if (loading || spec == null) return;
                spec.Step = (int)stepBox.Value;
                ShowStepUnit();
                Fire();
            };
            stepRow.Controls.Add(new Label { Text = "Each click:", AutoSize = true, Margin = new Padding(0, S(4), S(4), 0) });
            stepRow.Controls.Add(stepBox);
            stepRow.Controls.Add(stepUnit);
            col.Controls.Add(stepRow);
        }
        col.Controls.Add(tryButton);
        Controls.Add(col);
    }

    /// <summary>Shows the bound action's click amount again (after it was changed from outside).</summary>
    public void UpdateStep()
    {
        if (stepRow == null || spec == null) return;
        var info = Actions.StepInfo(spec);
        stepRow.Visible = info != null;
        if (info == null) return;
        bool was = loading;
        loading = true;
        stepBox.Maximum = info.Value.Max;
        stepBox.Value = Actions.Step(spec);
        loading = was;
        ShowStepUnit();
    }

    void ShowStepUnit()
    {
        var info = Actions.StepInfo(new ActionSpec { Type = spec.Type, Target = spec.Target, Step = Actions.Step(spec) });
        stepUnit.Text = info?.Unit ?? "";
    }

    int S(float v) => (int)Math.Round(v * s);
    void Fire() { if (!loading) Changed?.Invoke(this, EventArgs.Empty); }

    public void Bind(ActionSpec a)
    {
        spec = a;
        loading = true;
        int idx = Array.FindIndex(Actions.Types, t => t.Id == a.Type);
        typeBox.SelectedIndex = idx < 0 ? 0 : idx;
        loading = false;
        BuildBody();
    }

    void OnTypeChanged(object sender, EventArgs e)
    {
        if (loading || spec == null) return;
        string id = Actions.Types[typeBox.SelectedIndex].Id;
        if (id == spec.Type) return;
        spec.Type = id;
        spec.Args = "";
        spec.Hidden = false;
        spec.Step = 0;
        spec.Target = id switch { "system" => "playpause", "page" => "next", "scroll" => "down", "brightness" => "up", _ => "" };
        BuildBody();
        Fire();
    }

    void BuildBody()
    {
        body.SuspendLayout();
        var old = body.Controls.Cast<Control>().ToArray();
        body.Controls.Clear();
        foreach (var c in old) c.Dispose();

        switch (spec.Type)
        {
            case "app":
                body.Controls.Add(Caption("Program or file (tip: Browse starts in your Start menu):"));
                body.Controls.Add(PathRow(spec.Target, v => spec.Target = v, BrowseProgram));
                body.Controls.Add(Caption("Extra options for the program (optional):"));
                body.Controls.Add(Field(spec.Args, v => spec.Args = v));
                break;
            case "folder":
                body.Controls.Add(Caption("Folder:"));
                body.Controls.Add(PathRow(spec.Target, v => spec.Target = v, BrowseFolder));
                break;
            case "website":
                body.Controls.Add(Caption("Web address, for example youtube.com:"));
                body.Controls.Add(Field(spec.Target, v => spec.Target = v));
                break;
            case "hotkey":
                body.Controls.Add(Caption("Click the box, then press the keys together:"));
                body.Controls.Add(HotkeyRow());
                body.Controls.Add(Caption("To try it, close this window and press the deck button.", gray: true));
                break;
            case "text":
                body.Controls.Add(Caption("Text to type:"));
                body.Controls.Add(Field(spec.Target, v => spec.Target = v, multiline: true));
                body.Controls.Add(Caption("To try it, close this window and press the deck button.", gray: true));
                break;
            case "system": body.Controls.Add(Choice(Actions.SystemOptions)); break;
            case "page": body.Controls.Add(Choice(Actions.PageOptions(host.PageCount).ToArray())); break;
            case "scroll": body.Controls.Add(Choice(Actions.ScrollOptions)); break;
            case "brightness": body.Controls.Add(Choice(Actions.BrightnessOptions)); break;
            case "command":
                body.Controls.Add(Caption("Command (runs in Command Prompt):"));
                body.Controls.Add(Field(spec.Target, v => spec.Target = v));
                var hide = new CheckBox { Text = "Hide the command window", AutoSize = true, Checked = spec.Hidden };
                hide.CheckedChanged += (_, __) => { spec.Hidden = hide.Checked; Fire(); };
                body.Controls.Add(hide);
                break;
        }
        tryButton.Visible = spec.Type != "none" && spec.Type != "hotkey" && spec.Type != "text";
        UpdateStep();
        body.ResumeLayout();
    }

    Label Caption(string text, bool gray = false) => new Label
    {
        Text = text, AutoSize = true, MaximumSize = new Size(S(330), 0), Margin = new Padding(0, S(4), 0, S(2)),
        ForeColor = gray ? SystemColors.GrayText : SystemColors.ControlText,
    };

    TextBox Field(string value, Action<string> set, bool multiline = false)
    {
        var box = new TextBox { Text = value ?? "", Width = S(320), Multiline = multiline, Height = multiline ? S(70) : 0, ScrollBars = multiline ? ScrollBars.Vertical : ScrollBars.None };
        if (multiline) box.AcceptsReturn = true;
        box.TextChanged += (_, __) => { set(box.Text); Fire(); };
        return box;
    }

    Control PathRow(string value, Action<string> set, Func<string, string> browse)
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        var box = new TextBox { Text = value ?? "", Width = S(230) };
        box.TextChanged += (_, __) => { set(box.Text); Fire(); };
        var btn = new Button { Text = "Browse…", AutoSize = true, Margin = new Padding(S(4), 0, 0, 0) };
        btn.Click += (_, __) => { string picked = browse(box.Text); if (picked != null) box.Text = picked; };
        row.Controls.Add(box);
        row.Controls.Add(btn);
        return row;
    }

    Control Choice((string Id, string Name)[] options)
    {
        var box = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(320) };
        foreach (var o in options) box.Items.Add(o.Name);
        int idx = Array.FindIndex(options, o => o.Id == spec.Target);
        if (idx < 0) { idx = 0; spec.Target = options[0].Id; }
        box.SelectedIndex = idx;
        box.SelectedIndexChanged += (_, __) =>
        {
            spec.Target = options[box.SelectedIndex].Id;
            spec.Step = 0;   // the amount means something else now (tracks, not % volume): start from the usual one
            UpdateStep();
            Fire();
        };
        return box;
    }

    Control HotkeyRow()
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        var box = new HotkeyBox { Width = S(180), Text = Hotkey.Friendly(spec.Target) };
        var win = new CheckBox { Text = "Also hold the Windows key", AutoSize = true, Checked = HasWin(spec.Target), Margin = new Padding(S(6), S(3), 0, 0) };
        var clear = new Button { Text = "Clear", AutoSize = true, Margin = new Padding(S(4), 0, 0, 0) };

        box.Captured += keyData =>
        {
            spec.Target = Hotkey.Make((keyData & Keys.Control) != 0, (keyData & Keys.Alt) != 0, (keyData & Keys.Shift) != 0, win.Checked, keyData & Keys.KeyCode);
            box.Text = Hotkey.Friendly(spec.Target);
            Fire();
        };
        win.CheckedChanged += (_, __) =>
        {
            var parts = (spec.Target ?? "").Split('+').Select(p => p.Trim()).Where(p => p.Length > 0 && !p.Equals("Win", StringComparison.OrdinalIgnoreCase)).ToList();
            if (win.Checked) parts.Insert(parts.Count(p => p is "Ctrl" or "Alt" or "Shift"), "Win");
            spec.Target = string.Join("+", parts);
            box.Text = Hotkey.Friendly(spec.Target);
            Fire();
        };
        clear.Click += (_, __) => { spec.Target = win.Checked ? "Win" : ""; box.Text = Hotkey.Friendly(spec.Target); Fire(); };

        row.Controls.Add(box);
        row.Controls.Add(clear);
        var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        col.Controls.Add(row);
        col.Controls.Add(win);
        return col;
    }

    static bool HasWin(string text) => (text ?? "").Split('+').Any(p => p.Trim().Equals("Win", StringComparison.OrdinalIgnoreCase));

    string BrowseProgram(string current)
    {
        using var dlg = new OpenFileDialog
        {
            Title = "Choose a program or file",
            Filter = "Programs and shortcuts|*.exe;*.lnk;*.bat;*.cmd|All files|*.*",
            DereferenceLinks = true,
        };
        try
        {
            string start = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonStartMenu), "Programs");
            dlg.InitialDirectory = File.Exists(current) ? Path.GetDirectoryName(current) : start;
        }
        catch { }
        return dlg.ShowDialog(FindForm()) == DialogResult.OK ? dlg.FileName : null;
    }

    string BrowseFolder(string current)
    {
        using var dlg = new FolderBrowserDialog { Description = "Choose a folder", ShowNewFolderButton = false };
        if (Directory.Exists(current)) dlg.SelectedPath = current;
        return dlg.ShowDialog(FindForm()) == DialogResult.OK ? dlg.SelectedPath : null;
    }
}

/// <summary>A box that records the key combination pressed while it has focus.</summary>
internal sealed class HotkeyBox : TextBox
{
    public event Action<Keys> Captured;

    public HotkeyBox()
    {
        ReadOnly = true;
        ShortcutsEnabled = false;
        BackColor = SystemColors.Window;
        Cursor = Cursors.Hand;
    }

    protected override bool IsInputKey(Keys keyData) => true;

    protected override bool ProcessCmdKey(ref Message msg, Keys keyData)
    {
        Keys code = keyData & Keys.KeyCode;
        if (code is Keys.ShiftKey or Keys.ControlKey or Keys.Menu or Keys.LWin or Keys.RWin or Keys.None) return true;
        Captured?.Invoke(keyData);
        return true;
    }
}
