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
    readonly bool turn;
    readonly FlowLayoutPanel stepRow;   // how much one click does (knob turns), or one Brighter / Dimmer press
    readonly NumericUpDown stepBox;
    readonly Label stepLead, stepUnit;
    ActionSpec spec;
    bool loading, stepShown = true;

    public event EventHandler Changed;

    /// <param name="turn">
    /// True for a knob turn: shows "Each click: [n]" for actions that have an amount. Presses show "Each press: [n]"
    /// for deck brightness only.
    /// </param>
    public ActionEditor(IActionHost host, float scale, bool turn = false)
    {
        this.host = host;
        this.turn = turn;
        s = scale;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;
        Margin = Padding.Empty;

        var col = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty, Location = Point.Empty,
        };
        typeBox = new PickBox { Width = S(320) };
        foreach (var t in Actions.Types) typeBox.Items.Add(t.Name);
        typeBox.SelectedIndexChanged += OnTypeChanged;

        body = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0, S(4), 0, 0),
        };
        tryButton = new Button { Text = Names.Of("Test", "Try it now"), AutoSize = true, Margin = new Padding(0, S(6), 0, 0) };
        tryButton.Click += (_, __) =>
        {
            try { Actions.Run(spec, host); }
            catch (Exception ex) { MessageBox.Show(FindForm(), Names.Of("Action failed:\n\n", "That didn't work:\n\n") + ex.Message, "DeckPad", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        };
        col.Controls.Add(typeBox);
        col.Controls.Add(body);
        stepRow = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, S(6), 0, 0) };
        stepBox = new NumberBox { Minimum = 1, Maximum = 20, Value = 1, Width = S(56) };
        stepLead = new Label { AutoSize = true, Margin = new Padding(0, S(4), S(4), 0) };
        stepUnit = new Label { AutoSize = true, Margin = new Padding(S(4), S(4), 0, 0) };
        stepBox.ValueChanged += (_, __) =>
        {
            if (loading || spec == null) return;
            Actions.SetStep(spec, (int)stepBox.Value);
            ShowStepUnit();
            Fire();
        };
        stepRow.Controls.Add(stepLead);
        stepRow.Controls.Add(stepBox);
        stepRow.Controls.Add(stepUnit);
        col.Controls.Add(stepRow);
        col.Controls.Add(tryButton);
        Controls.Add(col);
    }

    /// <summary>Shows the bound action's click amount again (after it was changed from outside).</summary>
    public void UpdateStep()
    {
        if (spec == null) return;
        var info = Actions.StepInfo(spec);
        bool show = info != null && (turn || spec.Type == "brightness");
        // Only when it changes: making a control visible also makes Windows create it at once, off screen and slowly.
        if (stepShown != show) stepRow.Visible = stepShown = show;
        if (!show) return;
        bool was = loading;
        loading = true;
        stepBox.Minimum = info.Value.Min;
        stepBox.Maximum = info.Value.Max;
        stepBox.Value = Actions.Step(spec);
        loading = was;
        stepLead.Text = Names.Of("Step:", turn ? "Each click:" : "Each press:");
        ShowStepUnit();
    }

    void ShowStepUnit()
    {
        var info = Actions.StepInfo(new ActionSpec { Type = spec.Type, Target = spec.Target, Step = Actions.Step(spec) });
        stepUnit.Text = info?.Unit ?? "";
    }

    int S(float v) => (int)Math.Round(v * s);
    void Fire()
    {
        if (loading) return;
        if (spec != null) OpenedWindows.Forget(spec);   // a changed action no longer closes what the old one opened
        Changed?.Invoke(this, EventArgs.Empty);
    }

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
        spec.SecondPressCloses = false;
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
                body.Controls.Add(Caption(Names.Of("Path:", "Program or file (tip: Browse starts in your Start menu):")));
                var options = Field(spec.Args, v => spec.Args = v);
                body.Controls.Add(PathRow(spec.Target, v => spec.Target = v, current =>
                {
                    string picked = BrowseProgram(current);
                    if (picked == null) return null;
                    // Some programs only start with the options in their shortcut (Discord: Update.exe --processStart ...).
                    string wanted = "";
                    if (picked.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) && Install.ReadShortcut(picked, out var target, out var args))
                    {
                        picked = target;
                        wanted = args;
                    }
                    else if (string.Equals(picked, current, StringComparison.OrdinalIgnoreCase)) return picked;   // the same one: keep its options
                    options.Text = wanted;
                    return picked;
                }));
                body.Controls.Add(Caption(Names.Of("Arguments:", "Extra options for the program (optional):")));
                body.Controls.Add(options);
                if (!turn)
                {
                    var again = new CheckBox { Text = Names.Of("Toggle window", "Press again to close"), AutoSize = true, Checked = spec.SecondPressCloses, Margin = new Padding(0, S(8), 0, 0) };
                    again.CheckedChanged += (_, __) => { spec.SecondPressCloses = again.Checked; Fire(); };
                    body.Controls.Add(again);
                    Hint("Closes the window the first press opened, as its X button would. A program that was already open is left alone.");
                }
                break;
            case "folder":
                body.Controls.Add(Caption("Folder:"));
                body.Controls.Add(PathRow(spec.Target, v => spec.Target = v, BrowseFolder));
                break;
            case "website":
                body.Controls.Add(Caption(Names.Of("URL:", "Web address, for example youtube.com:")));
                body.Controls.Add(Field(spec.Target, v => spec.Target = v));
                break;
            case "hotkey":
                body.Controls.Add(Caption(Names.Of("Hotkey:", "Click the box, then press the keys together:")));
                body.Controls.Add(HotkeyRow());
                Hint("To try it, close this window and press the deck button.");
                break;
            case "text":
                body.Controls.Add(Caption(Names.Of("Text:", "Text to type:")));
                body.Controls.Add(Field(spec.Target, v => spec.Target = v, multiline: true));
                Hint("To try it, close this window and press the deck button.");
                break;
            case "system": body.Controls.Add(Choice(Actions.SystemOptions)); break;
            case "page": body.Controls.Add(Choice(Actions.PageOptions(host.PageCount).ToArray())); break;
            case "scroll": body.Controls.Add(Choice(Actions.ScrollOptions)); break;
            case "brightness": BrightnessBody(); break;
            case "command":
                body.Controls.Add(Caption(Names.Of("Command:", "Command (runs in Command Prompt):")));
                body.Controls.Add(Field(spec.Target, v => spec.Target = v));
                var hide = new CheckBox { Text = Names.Of("Hide window", "Hide the command window"), AutoSize = true, Checked = spec.Hidden };
                hide.CheckedChanged += (_, __) => { spec.Hidden = hide.Checked; Fire(); };
                body.Controls.Add(hide);
                break;
        }
        tryButton.Visible = spec.Type != "none" && spec.Type != "hotkey" && spec.Type != "text";
        UpdateStep();
        body.ResumeLayout();
    }

    Label Caption(string text, bool gray = false)
    {
        var label = new Label { Text = text, AutoSize = true, MaximumSize = new Size(S(330), 0), Margin = new Padding(0, S(4), 0, S(2)) };
        return gray ? Theme.AsHelp(label) : label;
    }

    /// <summary>A gray line under a setting that explains it. The standard names go without.</summary>
    void Hint(string text)
    {
        if (Names.Descriptive) body.Controls.Add(Caption(text, gray: true));
    }

    TextBox Field(string value, Action<string> set, bool multiline = false)
    {
        TextBox box = multiline
            ? new LinesBox { Multiline = true, Height = S(70), ScrollBars = ScrollBars.Vertical, AcceptsReturn = true }
            : new TextBox();
        box.Text = value ?? "";
        box.Width = S(320);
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
        var box = new PickBox { Width = S(320) };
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

    /// <summary>
    /// Brighter, Dimmer or Toggle. Under Toggle: between two levels ("Between [10] % and [80] %") or screen on / off.
    /// All parts are made once and shown or hidden, so nothing is thrown away while one of its own events runs.
    /// </summary>
    void BrightnessBody()
    {
        var options = Actions.BrightnessOptions;
        if (!Actions.IsToggle(spec.Target) && spec.Target != "down") spec.Target = "up";
        var box = new PickBox { Width = S(320) };
        foreach (var o in options) box.Items.Add(o.Name);
        box.SelectedIndex = Actions.IsToggle(spec.Target) ? 2 : spec.Target == "down" ? 1 : 0;

        var modes = new FlowLayoutPanel
        {
            FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true,
            AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(S(2), S(4), 0, 0),
        };
        var between = new RadioButton { Text = Actions.ToggleModes[0].Name, AutoSize = true, Margin = new Padding(0, 0, 0, S(2)) };
        var onOff = new RadioButton { Text = Actions.ToggleModes[1].Name, AutoSize = true, Margin = Padding.Empty };
        var levels = LevelsRow();
        var levelsNote = Caption("Each press goes to the other level. 0 % turns the screen off.", gray: true);
        var offNote = Caption("Turns the deck screen off, then back on at the brightness it had.", gray: true);
        modes.Controls.AddRange(new Control[] { between, onOff, levels, levelsNote, offNote });

        void ShowMode()
        {
            modes.Visible = Actions.IsToggle(spec.Target);
            if (spec.Target == "toggle") between.Checked = true;
            if (spec.Target == "onoff") onOff.Checked = true;
            levels.Visible = spec.Target == "toggle";
            levelsNote.Visible = Names.Descriptive && spec.Target == "toggle";
            offNote.Visible = Names.Descriptive && spec.Target == "onoff";
            UpdateStep();   // "Each press" for Brighter and Dimmer only
        }
        void Pick(string target)
        {
            if (spec.Target == target) return;
            spec.Target = target;
            ShowMode();
            Fire();
        }

        box.SelectedIndexChanged += (_, __) =>
        {
            string id = options[box.SelectedIndex].Id;
            if (id == "toggle" && Actions.IsToggle(spec.Target)) return;
            spec.Step = 0;   // an amount and a level mean different things: start from the usual one
            spec.Level = 0;
            ShowLevels(levels);
            Pick(id);        // a new Toggle starts as "between two levels"
        };
        between.CheckedChanged += (_, __) => { if (between.Checked) Pick("toggle"); };
        onOff.CheckedChanged += (_, __) => { if (onOff.Checked) Pick("onoff"); };

        body.Controls.Add(box);
        body.Controls.Add(modes);
        ShowMode();
    }

    /// <summary>"Between [first] % and [second] %" for "Toggle, between two levels".</summary>
    Control LevelsRow()
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, S(6), 0, 0) };
        var first = new NumberBox { Minimum = 0, Maximum = 100, Width = S(56) };
        var second = new NumberBox { Minimum = 0, Maximum = 100, Width = S(56) };
        void Save(object _, EventArgs __)
        {
            if (loading || spec == null) return;
            Actions.SetToggleLevels(spec, (int)first.Value, (int)second.Value);
            Fire();
        }
        first.ValueChanged += Save;
        second.ValueChanged += Save;
        row.Controls.Add(Words(Names.Of("Levels:", "Between"), left: 0));
        row.Controls.Add(first);
        row.Controls.Add(Words(Names.Of("% /", "% and")));
        row.Controls.Add(second);
        row.Controls.Add(Words("%"));
        ShowLevels(row);
        return row;
    }

    /// <summary>Puts the bound action's two toggle levels in the row's two number boxes.</summary>
    void ShowLevels(Control row)
    {
        var boxes = row.Controls.OfType<NumericUpDown>().ToArray();
        var (first, second) = Actions.ToggleLevels(spec);
        bool was = loading;
        loading = true;
        boxes[0].Value = first;
        boxes[1].Value = second;
        loading = was;
    }

    Label Words(string text, int left = -1) =>
        new Label { Text = text, AutoSize = true, Margin = new Padding(left < 0 ? S(4) : left, S(4), S(4), 0) };

    Control HotkeyRow()
    {
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        var box = new HotkeyBox { Width = S(180), Text = Hotkey.Friendly(spec.Target) };
        var win = new CheckBox { Text = Names.Of("Win", "Also hold the Windows key"), AutoSize = true, Checked = HasWin(spec.Target), Margin = new Padding(S(6), S(3), 0, 0) };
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
            Title = Names.Of("App", "Choose a program or file"),
            Filter = "Programs and shortcuts|*.exe;*.lnk;*.bat;*.cmd|All files|*.*",
            DereferenceLinks = false,   // a shortcut comes back as itself, so its options can be read too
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
        using var dlg = new FolderBrowserDialog { Description = Names.Of("Folder", "Choose a folder"), ShowNewFolderButton = false };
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
        Theme.AsTyping(this);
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
