using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace DeckPad;

/// <summary>The settings window.</summary>
internal sealed class MainForm : Form
{
    static readonly string[] Palette =
    {
        "#202020", "#455A64", "#1565C0", "#00838F", "#2E7D32", "#9E9D24", "#EF6C00", "#C62828", "#AD1457", "#6A1B9A",
    };

    /// <summary>Same count as the backgrounds. Light shades, so they read well on the dark backgrounds; black for light ones.</summary>
    static readonly string[] TextPalette =
    {
        "#FFFFFF", "#000000", "#90CAF9", "#80DEEA", "#A5D6A7", "#FFF176", "#FFB74D", "#EF9A9A", "#F48FB1", "#CE93D8",
    };

    readonly TrayApp app;
    readonly float s;
    readonly DeckView view;
    readonly Panel editor;
    readonly Label pageLabel, statusLabel, brightValue;
    readonly Button prevButton, nextButton, deleteButton;
    readonly TrackBar brightness;
    readonly CheckBox startup;
    readonly ComboBox darkMode;
    readonly Dictionary<int, Bitmap> previews = new Dictionary<int, Bitmap>();
    DeckControl selected = DeckControl.Key1;
    bool loading;

    // Parts of the key editor that need refreshing.
    PictureBox lookPreview;
    TextBox labelBox;
    Button programIconButton;

    public MainForm(TrayApp app)
    {
        this.app = app;
        Text = "DeckPad: set up your deck";
        Icon = TrayApp.AppIcon;
        Font = SystemFonts.MessageBoxFont;
        AutoScaleMode = AutoScaleMode.None;
        s = DeviceDpi / 96f;
        StartPosition = FormStartPosition.CenterScreen;
        ClientSize = new Size(S(1000), S(640));
        MinimumSize = new Size(S(900), S(560));
        Theme.AsPage(this);

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3 };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));

        // ---- Top: pages ----
        var top = new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = false, Padding = new Padding(S(10), S(8), S(10), S(2)) };
        prevButton = MakeButton("◀", () => app.SetPage(app.PageIndex - 1));
        pageLabel = new Label { AutoSize = true, Font = new Font(Font.FontFamily, Font.Size + 2, FontStyle.Bold), Margin = new Padding(S(6), S(5), S(6), 0) };
        nextButton = MakeButton("▶", () => app.SetPage(app.PageIndex + 1));
        var addButton = MakeButton("Add page", AddPage);
        var renameButton = MakeButton("Rename page", RenamePage);
        deleteButton = MakeButton("Delete page", DeletePage);
        addButton.Margin = new Padding(S(18), S(3), S(3), S(3));
        top.Controls.AddRange(new Control[] { prevButton, pageLabel, nextButton, addButton, renameButton, deleteButton });

        // Dark mode, at the right end of the same row.
        var look = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, WrapContents = false, Padding = new Padding(0, S(8), S(10), S(2)) };
        var darkLabel = new Label { Text = "Dark mode:", AutoSize = true, Margin = new Padding(0, S(7), 0, 0) };
        darkMode = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(130), Margin = new Padding(S(4), S(3), 0, 0) };
        foreach (var c in Theme.Choices) darkMode.Items.Add(c.Name);
        darkMode.SelectedIndexChanged += (_, __) =>
        {
            if (!loading && darkMode.SelectedIndex >= 0) app.SetDarkMode(Theme.Choices[darkMode.SelectedIndex].Id);
        };
        look.Controls.AddRange(new Control[] { darkLabel, darkMode });
        var header = new TableLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        header.Controls.Add(top, 0, 0);
        header.Controls.Add(look, 1, 0);

        // ---- Middle: deck picture + editor ----
        var middle = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1 };
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        middle.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        middle.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

        var left = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, Padding = new Padding(S(8), S(4), S(8), 0) };
        view = new DeckView(s) { KeyArt = KeyArt, Caption = CaptionFor };
        view.ControlClicked += c => Select(c, fromDeck: false);
        left.Controls.Add(view);
        left.Controls.Add(Theme.AsHelp(new Label
        {
            AutoSize = true, MaximumSize = new Size(S(470), 0), Margin = new Padding(S(4), S(8), 0, 0),
            Text = "Click a key, button or knob in the picture to change what it does.\r\n" +
                   "Pressing a button on the deck lights it up in this picture.\r\n" +
                   "Changes are saved straight away.",
        }));

        editor = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(S(6), S(4), S(10), S(10)) };
        middle.Controls.Add(left, 0, 0);
        middle.Controls.Add(editor, 1, 0);

        // ---- Bottom: status and general settings ----
        var bottom = Theme.AsBar(new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Padding = new Padding(S(10), S(6), S(10), S(6)) });
        statusLabel = new Label { AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, S(8), S(20), 0) };
        var brightLabel = new Label { Text = "Deck brightness:", AutoSize = true, Margin = new Padding(0, S(8), 0, 0) };
        brightness = new TrackBar { Minimum = 0, Maximum = 100, TickFrequency = 10, SmallChange = 10, LargeChange = 10, Width = S(120), AutoSize = false, Height = S(32), TickStyle = TickStyle.None };
        brightValue = new Label { AutoSize = true, MinimumSize = new Size(S(34), 0), Margin = new Padding(0, S(8), 0, 0) };
        brightness.ValueChanged += (_, __) =>
        {
            ShowBrightnessValue();
            if (!loading) app.SetBrightness(brightness.Value);
        };
        startup = new CheckBox { Text = "Start with Windows", AutoSize = true, Margin = new Padding(S(10), S(7), S(10), 0), Checked = Startup.IsOn() };
        startup.CheckedChanged += (_, __) =>
        {
            try { Startup.Set(startup.Checked); }
            catch (Exception ex) { MessageBox.Show(this, "Could not change this setting:\n" + ex.Message, "DeckPad"); }
        };
        bottom.Controls.AddRange(new Control[]
        {
            statusLabel, brightLabel, brightness, brightValue, startup,
            MakeButton("Save a copy…", ExportSetup), MakeButton("Load a copy…", ImportSetup), MakeButton("Help", ShowHelp),
        });

        root.Controls.Add(header, 0, 0);
        root.Controls.Add(middle, 0, 1);
        root.Controls.Add(bottom, 0, 2);
        Controls.Add(root);

        Theme.Follow(this);   // also colours everything added later, such as the editor on the right
        Reload();
    }

    int S(float v) => (int)Math.Round(v * s);

    Button MakeButton(string text, Action onClick)
    {
        var b = new Button { Text = text, AutoSize = true, Margin = new Padding(S(3)), Padding = new Padding(S(4), 0, S(4), 0) };
        b.Click += (_, __) => onClick();
        return b;
    }

    // ---- Called by TrayApp --------------------------------------------------

    public void Reload()
    {
        ClearPreviews();
        SyncBrightness();
        SyncDarkMode();
        UpdatePageBar();
        UpdateStatus();
        view.Selected = selected;
        ShowEditor();
    }

    public void OnPageChanged()
    {
        ClearPreviews();
        UpdatePageBar();
        if ((int)selected <= 5 || IsPageAction()) ShowEditor();
        view.Invalidate();
    }

    public void KeysChanged()
    {
        ClearPreviews();
        view.Invalidate();
        if (lookPreview != null && (int)selected <= 5) UpdatePreview(app.CurrentPage.Keys[(int)selected]);
    }

    public void Flash(DeckControl c) => view.Flash(c);

    public void SyncBrightness()
    {
        loading = true;
        brightness.Value = Math.Max(brightness.Minimum, Math.Min(brightness.Maximum, app.Cfg.Brightness));
        loading = false;
        ShowBrightnessValue();
    }

    void ShowBrightnessValue() => brightValue.Text = brightness.Value == 0 ? "Off" : brightness.Value + "%";

    void SyncDarkMode()
    {
        loading = true;
        int i = Array.FindIndex(Theme.Choices, c => c.Id == app.Cfg.DarkMode);
        darkMode.SelectedIndex = i < 0 ? 0 : i;
        loading = false;
    }

    /// <summary>Light and dark were switched (by the setting here or by Windows).</summary>
    public void ThemeChanged()
    {
        SuspendLayout();
        Theme.Apply(this);
        UpdateStatus();
        ResumeLayout();
        Invalidate(true);
        foreach (var picker in OwnedForms.OfType<SymbolPicker>())   // open while Windows switched
        {
            Theme.Apply(picker);
            picker.Invalidate(true);
        }
    }

    public void UpdateStatus()
    {
        if (app.Deck.Connected)
        {
            var m = app.Deck.Model;
            statusLabel.Text = "● Deck connected" + (m != null ? ": " + m.Name + (m.Tested ? "" : " (not tested with DeckPad)") : "");
            statusLabel.ForeColor = Theme.Good;
        }
        else
        {
            statusLabel.Text = "● Deck not found. Plug it in; DeckPad keeps looking.";
            statusLabel.ForeColor = Theme.Bad;
        }
    }

    protected override void OnFormClosing(FormClosingEventArgs e)
    {
        if (e.CloseReason == CloseReason.UserClosing && !app.Quitting)
        {
            e.Cancel = true;
            Hide();
            app.SettingsHidden();
            return;
        }
        base.OnFormClosing(e);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) ClearPreviews();
        base.Dispose(disposing);
    }

    // ---- Picture of the deck --------------------------------------------------

    Bitmap KeyArt(int index, int size)
    {
        if (!previews.TryGetValue(index, out var bmp) || bmp.Width != size)
        {
            bmp?.Dispose();
            var slot = app.CurrentPage.Keys[index];
            bmp = IconRenderer.Render(slot.Icon, size, app.IsAlert(slot));
            previews[index] = bmp;
        }
        return bmp;
    }

    string CaptionFor(DeckControl c)
    {
        int i = (int)c;
        if (i >= 6 && i <= 8) return Actions.Describe(app.Cfg.Buttons[i - 6]);
        if (i >= 9) return Presets.Caption(app.Cfg.Knobs[i - 9]);
        return "";
    }

    void ClearPreviews()
    {
        foreach (var b in previews.Values) b.Dispose();
        previews.Clear();
    }

    void Select(DeckControl c, bool fromDeck)
    {
        if (fromDeck) view.Flash(c);
        if (c == selected && editor.Controls.Count > 0) return;   // already showing it: don't rebuild on every knob click
        selected = c;
        view.Selected = c;
        ShowEditor();
    }

    bool IsPageAction() => false;

    // ---- Pages ------------------------------------------------------------------

    void UpdatePageBar()
    {
        int n = app.Cfg.Pages.Count;
        pageLabel.Text = $"Page {app.PageIndex + 1} of {n}: {app.CurrentPage.Name}";
        prevButton.Enabled = nextButton.Enabled = deleteButton.Enabled = n > 1;
    }

    void AddPage()
    {
        int at = app.PageIndex + 1;
        app.Cfg.Pages.Insert(at, new Page { Name = "Page " + (app.Cfg.Pages.Count + 1) });
        app.Cfg.Normalize();
        app.ConfigChanged();
        bool noSwitcher = !app.Cfg.Buttons.Any(b => b.Type == "page") && !app.Cfg.Knobs.Any(k => k.Left.Type == "page" || k.Right.Type == "page" || k.Press.Type == "page")
                          && !app.Cfg.Pages.SelectMany(p => p.Keys).Any(k => k.Action.Type == "page");
        app.SetPage(at);
        ShowEditor();
        if (noSwitcher)
            MessageBox.Show(this, "Page added. To switch pages on the deck, set a button or knob to \"Switch page\".", "DeckPad", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    void RenamePage()
    {
        var page = app.CurrentPage;   // the deck can switch pages while the question is open
        string name = Microsoft.VisualBasic.Interaction.InputBox("Name for this page:", "Rename page", page.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        page.Name = name.Trim();
        app.ConfigChanged();
        UpdatePageBar();
    }

    void DeletePage()
    {
        if (app.Cfg.Pages.Count <= 1) return;
        var page = app.CurrentPage;   // the deck can switch pages while the question is open
        if (MessageBox.Show(this, $"Delete page \"{page.Name}\" and its 6 keys?", "Delete page", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        int at = app.Cfg.Pages.IndexOf(page);
        if (at < 0) return;
        int shown = app.PageIndex > at ? app.PageIndex - 1 : app.PageIndex;
        app.Cfg.Pages.RemoveAt(at);
        app.ConfigChanged();
        app.SetPage(Math.Min(shown, app.Cfg.Pages.Count - 1));
        ShowEditor();
    }

    // ---- Editor ---------------------------------------------------------------------

    static string TitleOf(DeckControl c) => c switch
    {
        DeckControl.Key1 => "Screen key 1 (top left)",
        DeckControl.Key2 => "Screen key 2 (top middle)",
        DeckControl.Key3 => "Screen key 3 (top right)",
        DeckControl.Key4 => "Screen key 4 (bottom left)",
        DeckControl.Key5 => "Screen key 5 (bottom middle)",
        DeckControl.Key6 => "Screen key 6 (bottom right)",
        DeckControl.ButtonLeft => "Left button",
        DeckControl.ButtonMiddle => "Middle button",
        DeckControl.ButtonRight => "Right button",
        DeckControl.KnobBig => "Big knob (top)",
        DeckControl.KnobLeft => "Small knob (left)",
        _ => "Small knob (right)",
    };

    void ShowEditor()
    {
        editor.SuspendLayout();
        var old = editor.Controls.Cast<Control>().ToArray();
        editor.Controls.Clear();
        foreach (var c in old) c.Dispose();
        lookPreview = null;
        labelBox = null;
        programIconButton = null;

        var col = Column();
        col.Controls.Add(new Label { Text = TitleOf(selected), AutoSize = true, Font = new Font(Font.FontFamily, Font.Size + 4, FontStyle.Bold), Margin = new Padding(0, 0, 0, S(2)) });
        int i = (int)selected;
        if (i <= 5) BuildKey(col, i);
        else if (i <= 8) BuildButton(col, i - 6);
        else BuildKnob(col, i - 9);

        editor.Controls.Add(col);
        editor.ResumeLayout();
        editor.AutoScrollPosition = Point.Empty;
    }

    FlowLayoutPanel Column() => new FlowLayoutPanel
    {
        FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = Padding.Empty,
    };

    FlowLayoutPanel Row() => new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = new Padding(0, S(2), 0, S(2)) };

    Label Note(string text) => Theme.AsHelp(new Label { Text = text, AutoSize = true, MaximumSize = new Size(S(400), 0), Margin = new Padding(0, 0, 0, S(4)) });

    GroupBox Group(string title, Control content)
    {
        var g = new TitledBox
        {
            Text = title, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, MinimumSize = new Size(S(390), 0),
            Padding = new Padding(S(8), S(4), S(10), S(10)), Margin = new Padding(0, S(6), 0, S(4)),
        };
        content.Location = new Point(S(12), S(24));
        g.Controls.Add(content);
        return g;
    }

    void BuildKey(FlowLayoutPanel col, int idx)
    {
        var slot = app.CurrentPage.Keys[idx];
        col.Controls.Add(Note($"Part of page {app.PageIndex + 1} ({app.CurrentPage.Name}). Each page has its own 6 keys."));
        var actionEditor = new ActionEditor(app, s);
        actionEditor.Bind(slot.Action);
        actionEditor.Changed += (_, __) =>
        {
            if (slot.Icon.Auto || Config.HasOldStarterLook(slot)) slot.Icon = Actions.AutoIcon(slot.Action, slot.Icon);
            KeyChanged(idx);
            SyncLook(slot);
        };
        col.Controls.Add(Group("When this key is pressed", actionEditor));
        col.Controls.Add(Group("How the key looks", BuildLook(slot, idx)));
    }

    Control BuildLook(KeySlot slot, int idx)
    {
        var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        lookPreview = new PictureBox { Size = new Size(S(96), S(96)), SizeMode = PictureBoxSizeMode.Zoom, Margin = new Padding(0, S(4), S(12), 0) };

        var right = Column();
        right.Controls.Add(new Label { Text = "Words on the key (leave empty for none):", AutoSize = true });
        labelBox = new TextBox { Width = S(210), Text = slot.Icon.Label };
        labelBox.TextChanged += (_, __) =>
        {
            if (loading) return;
            slot.Icon.Label = labelBox.Text;
            slot.Icon.Auto = false;
            KeyChanged(idx);
            UpdatePreview(slot);
        };
        right.Controls.Add(labelBox);

        var row1 = Row();
        row1.Controls.Add(MakeButton("Symbol…", () =>
        {
            using var dlg = new SymbolPicker(s);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            slot.Icon.Symbol = dlg.Chosen;
            slot.Icon.Image = "";
            slot.Icon.Auto = false;
            KeyChanged(idx);
            SyncLook(slot);
        }));
        row1.Controls.Add(MakeButton("Picture…", () => PickPicture(slot, idx)));
        programIconButton = MakeButton("Program's icon", () =>
        {
            string name = ProgramIcons.Save(slot.Action.Target);
            if (name.Length == 0) { MessageBox.Show(this, "Couldn't get an icon from that program.", "DeckPad"); return; }
            slot.Icon.Image = name;
            slot.Icon.Symbol = "";
            slot.Icon.Auto = false;
            KeyChanged(idx);
            SyncLook(slot);
        });
        row1.Controls.Add(programIconButton);
        right.Controls.Add(row1);

        var row2 = Row();
        row2.Controls.Add(MakeButton("No symbol or picture", () =>
        {
            slot.Icon.Symbol = "";
            slot.Icon.Image = "";
            slot.Icon.Auto = false;
            KeyChanged(idx);
            SyncLook(slot);
        }));
        row2.Controls.Add(MakeButton("Automatic", () =>
        {
            slot.Icon = Actions.AutoIcon(slot.Action, slot.Icon);
            KeyChanged(idx);
            SyncLook(slot);
        }));
        right.Controls.Add(row2);

        right.Controls.Add(new Label { Text = "Background colour:", AutoSize = true, Margin = new Padding(0, S(6), 0, 0) });
        AddSwatches(right, Palette, () => Colors.Parse(slot.Icon.Back, Color.Black), hex => { slot.Icon.Back = hex; KeyChanged(idx); UpdatePreview(slot); });
        right.Controls.Add(new Label { Text = "Text colour:", AutoSize = true, Margin = new Padding(0, S(6), 0, 0) });
        AddSwatches(right, TextPalette, () => Colors.Parse(slot.Icon.Fore, Color.White), hex => { slot.Icon.Fore = hex; KeyChanged(idx); UpdatePreview(slot); });

        grid.Controls.Add(lookPreview, 0, 0);
        grid.Controls.Add(right, 1, 0);
        UpdatePreview(slot);
        UpdateProgramIconButton(slot);
        return grid;
    }

    /// <summary>Two rows of 5 colour squares (keeps the editor narrow) and a "More…" button for any other colour.</summary>
    void AddSwatches(FlowLayoutPanel into, string[] palette, Func<Color> current, Action<string> pick)
    {
        var row = Row();
        foreach (var hex in palette)
        {
            if (row.Controls.Count == 5) { into.Controls.Add(row); row = Row(); }
            var sw = Theme.AsOwn(new Button
            {
                Size = new Size(S(24), S(24)), FlatStyle = FlatStyle.Flat, BackColor = Colors.Parse(hex, Color.Black),
                Margin = new Padding(0, 0, S(3), 0), Cursor = Cursors.Hand,
            });
            sw.FlatAppearance.BorderColor = Color.FromArgb(160, 160, 160);
            sw.Click += (_, __) => pick(hex);
            row.Controls.Add(sw);
        }
        row.Controls.Add(MakeButton("More…", () =>
        {
            using var cd = new ColorDialog { Color = current(), FullOpen = true };
            if (cd.ShowDialog(this) != DialogResult.OK) return;
            pick(Colors.Hex(cd.Color));
        }));
        into.Controls.Add(row);
    }

    void PickPicture(KeySlot slot, int idx)
    {
        using var dlg = new OpenFileDialog { Title = "Choose a picture for this key", Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            using (var test = Image.FromFile(dlg.FileName)) { }   // make sure it is a picture Windows can read
            slot.Icon.Image = Store.AddImage(dlg.FileName);
            slot.Icon.Symbol = "";
            slot.Icon.Auto = false;
            KeyChanged(idx);
            SyncLook(slot);
        }
        catch (Exception ex) { MessageBox.Show(this, "Couldn't use that picture:\n" + ex.Message, "DeckPad"); }
    }

    void KeyChanged(int idx)
    {
        if (previews.TryGetValue(idx, out var b)) { b.Dispose(); previews.Remove(idx); }
        view.Invalidate();
        app.ConfigChanged();
    }

    void SyncLook(KeySlot slot)
    {
        if (labelBox != null)
        {
            loading = true;
            labelBox.Text = slot.Icon.Label;
            loading = false;
        }
        UpdatePreview(slot);
        UpdateProgramIconButton(slot);
    }

    void UpdatePreview(KeySlot slot)
    {
        if (lookPreview == null) return;
        var old = lookPreview.Image;
        lookPreview.Image = IconRenderer.Render(slot.Icon, S(96), app.IsAlert(slot));
        old?.Dispose();
    }

    void UpdateProgramIconButton(KeySlot slot)
    {
        if (programIconButton == null) return;
        bool ok = false;
        try { ok = slot.Action.Type == "app" && File.Exists(Environment.ExpandEnvironmentVariables(slot.Action.Target ?? "")); } catch { }
        programIconButton.Enabled = ok;
    }

    void BuildButton(FlowLayoutPanel col, int b)
    {
        col.Controls.Add(Note("This button has no screen. It does the same thing on every page."));
        var actionEditor = new ActionEditor(app, s);
        actionEditor.Bind(app.Cfg.Buttons[b]);
        actionEditor.Changed += (_, __) => { view.Invalidate(); app.ConfigChanged(); };
        col.Controls.Add(Group("When this button is pressed", actionEditor));
    }

    void BuildKnob(FlowLayoutPanel col, int k)
    {
        var knob = app.Cfg.Knobs[k];
        col.Controls.Add(Note("The knob does the same thing on every page. Under each turn, \"Each click\" sets how much one click of the knob does."));

        var presetBox = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = S(340) };
        foreach (var p in Presets.All) presetBox.Items.Add(p.Name);
        presetBox.Items.Add("Custom (set each part below)");

        var turnLeft = new ActionEditor(app, s, turn: true);
        var turnRight = new ActionEditor(app, s, turn: true);
        var press = new ActionEditor(app, s);

        void BindAll()
        {
            turnLeft.Bind(knob.Left);
            turnRight.Bind(knob.Right);
            press.Bind(knob.Press);
        }
        void SyncPreset()
        {
            loading = true;
            string m = Presets.Match(knob);
            presetBox.SelectedIndex = m == null ? Presets.All.Length : Array.FindIndex(Presets.All, p => p.Id == m);
            loading = false;
        }

        presetBox.SelectedIndexChanged += (_, __) =>
        {
            if (loading || presetBox.SelectedIndex < 0 || presetBox.SelectedIndex >= Presets.All.Length) return;
            var p = Presets.Make(Presets.All[presetBox.SelectedIndex].Id);
            knob.Left = p.Left;
            knob.Right = p.Right;
            knob.Press = p.Press;
            BindAll();
            view.Invalidate();
            app.ConfigChanged();
        };
        EventHandler changed = (_, __) => { SyncPreset(); view.Invalidate(); app.ConfigChanged(); };
        turnLeft.Changed += changed;
        turnRight.Changed += changed;
        press.Changed += changed;

        BindAll();
        SyncPreset();
        col.Controls.Add(Group("Quick setup", presetBox));
        col.Controls.Add(Group("Turn left (anticlockwise)", turnLeft));
        col.Controls.Add(Group("Turn right (clockwise)", turnRight));
        col.Controls.Add(Group("Press the knob", press));
    }

    // ---- Save / load / help ---------------------------------------------------------

    void ExportSetup()
    {
        using var dlg = new SaveFileDialog { Title = "Save a copy of this setup", Filter = "DeckPad setup (*.deckpad)|*.deckpad", FileName = "My deck setup.deckpad" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            Store.Export(app.Cfg, dlg.FileName);
            MessageBox.Show(this, "Saved.\n\nTo use it on another computer, open DeckPad there and choose \"Load a copy…\". " +
                "Or put the file next to DeckPad.exe before DeckPad is started there for the first time.", "DeckPad", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) { MessageBox.Show(this, "Couldn't save:\n" + ex.Message, "DeckPad", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    void ImportSetup()
    {
        using var dlg = new OpenFileDialog { Title = "Load a saved setup", Filter = "DeckPad setup (*.deckpad)|*.deckpad" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (MessageBox.Show(this, "Replace your current setup with the one in this file?", "Load a copy", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try { app.ReplaceConfig(Store.Import(dlg.FileName)); }
        catch (Exception ex) { MessageBox.Show(this, "Couldn't load that file:\n" + ex.Message, "DeckPad", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    void ShowHelp()
    {
        string text =
            "DeckPad " + Program.Version + "\n\n" +
            "• Click a key, button or knob in the picture, then choose what it does. Changes save straight away.\n" +
            "• Screen keys belong to a page. Add pages for more keys, and set a button or knob to \"Switch page\".\n" +
            "• Buttons and knobs do the same thing on every page.\n" +
            "• Closing this window keeps DeckPad running in the background, so the deck keeps working. " +
            "To come back here, open DeckPad from the Start menu.\n" +
            "• To quit, right-click the DeckPad icon by the clock (it may be under the ^ arrow). " +
            "To remove it, use Settings > Apps.\n\n" +
            "Your settings are kept in:\n" + Store.Dir + "\n\n" +
            "Copy technical details to the clipboard (useful if something isn't working)?";
        if (MessageBox.Show(this, text, "DeckPad help", MessageBoxButtons.YesNo, MessageBoxIcon.Information) != DialogResult.Yes) return;
        try { Clipboard.SetText(app.Diagnostics()); MessageBox.Show(this, "Copied. Paste it into a message to whoever set up your deck.", "DeckPad"); }
        catch (Exception ex) { MessageBox.Show(this, ex.Message, "DeckPad"); }
    }
}

/// <summary>Grid of the built-in symbols.</summary>
internal sealed class SymbolPicker : Form
{
    readonly Font glyphFont = new Font(Symbols.FontName, 20f);
    public string Chosen { get; private set; }

    public SymbolPicker(float s)
    {
        Text = "Choose a symbol";
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = MinimizeBox = false;
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Font = SystemFonts.MessageBoxFont;
        ClientSize = new Size((int)(610 * s), (int)(470 * s));

        var flow = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding((int)(8 * s)) };
        var tips = new ToolTip();
        foreach (var (name, glyph) in Symbols.All)
        {
            var b = Theme.AsOwn(new Button
            {
                Text = glyph.ToString(), Font = glyphFont, Size = new Size((int)(64 * s), (int)(64 * s)), Margin = new Padding((int)(3 * s)),
                FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(40, 40, 42), ForeColor = Color.White, Cursor = Cursors.Hand,
            });
            if (Theme.Dark) b.FlatAppearance.BorderColor = Color.FromArgb(64, 64, 68);   // white frames are loud on a dark window
            tips.SetToolTip(b, name);
            b.Click += (_, __) => { Chosen = name; DialogResult = DialogResult.OK; };
            flow.Controls.Add(b);
        }
        Controls.Add(flow);
        Theme.Follow(this);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) glyphFont.Dispose();
        base.Dispose(disposing);
    }
}
