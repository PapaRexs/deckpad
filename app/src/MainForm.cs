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
    readonly Button prevButton, nextButton, deleteButton, updateButton;
    readonly TrackBar brightness;
    readonly CheckBox startup, longNames;
    readonly ComboBox darkMode;
    readonly Dictionary<int, Bitmap> previews = new Dictionary<int, Bitmap>();
    DeckControl selected = DeckControl.Key1;
    bool loading;
    readonly List<Action> named = new List<Action>();   // sets the texts that are there all the time (see Named)

    // Parts of the key editor that need refreshing.
    PictureBox lookPreview;
    TextBox labelBox;
    Button programIconButton;
    Label keyTitle, keyNote;
    ActionEditor keyAction;

    // The editors on the right are kept and shown again: making their controls is by far the slowest thing this window
    // does. All six keys share one, filled in again for each key; every button and knob has its own.
    FlowLayoutPanel keyPanel, shownPanel;
    readonly Dictionary<DeckControl, FlowLayoutPanel> otherPanels = new Dictionary<DeckControl, FlowLayoutPanel>();
    KeySlot keySlot;     // the key in keyPanel
    int keyIndex;
    bool editorBehind;   // the deck switched pages and the editor still shows the key from before
    readonly Timer editorTimer = new Timer { Interval = 60 };

    public MainForm(TrayApp app)
    {
        this.app = app;
        Named(this, "DeckPad", "DeckPad: set up your deck");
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
        var addButton = Named(MakeButton("", AddPage), "Add", "Add page");
        var renameButton = Named(MakeButton("", RenamePage), "Rename", "Rename page");
        deleteButton = Named(MakeButton("", DeletePage), "Delete", "Delete page");
        addButton.Margin = new Padding(S(18), S(3), S(3), S(3));
        top.Controls.AddRange(new Control[] { prevButton, pageLabel, nextButton, addButton, renameButton, deleteButton });

        // Dark mode, at the right end of the same row.
        var look = new FlowLayoutPanel { AutoSize = true, Anchor = AnchorStyles.Right, WrapContents = false, Padding = new Padding(0, S(8), S(10), S(2)) };
        var darkLabel = new Label { Text = "Dark mode:", AutoSize = true, Margin = new Padding(0, S(7), 0, 0) };
        darkMode = new PickBox { Width = S(130), Margin = new Padding(S(4), S(3), 0, 0) };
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
        var hint = Theme.AsHelp(new Label
        {
            AutoSize = true, MaximumSize = new Size(S(470), 0), Margin = new Padding(S(4), S(8), 0, 0), Visible = Names.Descriptive,
            Text = "Click a key, button or knob in the picture to change what it does.\r\n" +
                   "Pressing a button on the deck lights it up in this picture.\r\n" +
                   "Changes are saved straight away.",
        });
        named.Add(() => hint.Visible = Names.Descriptive);
        left.Controls.Add(hint);

        editor = new Panel { Dock = DockStyle.Fill, AutoScroll = true, Padding = new Padding(S(6), S(4), S(10), S(10)) };
        middle.Controls.Add(left, 0, 0);
        middle.Controls.Add(editor, 1, 0);

        // ---- Bottom: status and general settings ----
        var bottom = Theme.AsBar(new FlowLayoutPanel { AutoSize = true, Dock = DockStyle.Fill, WrapContents = true, Padding = new Padding(S(10), S(6), S(10), S(6)) });
        statusLabel = new Label { AutoSize = true, Font = new Font(Font, FontStyle.Bold), Margin = new Padding(0, S(8), S(20), 0) };
        var brightLabel = new Label { AutoSize = true, Margin = new Padding(0, S(8), 0, 0) };
        Named(brightLabel, "Brightness:", "Deck brightness:");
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
            catch (Exception ex) { MessageBox.Show(this, Names.Of("Startup setting failed:\n", "Could not change this setting:\n") + ex.Message, "DeckPad"); }
        };
        longNames = new CheckBox { Text = "Descriptive names", AutoSize = true, Margin = new Padding(0, S(7), S(10), 0) };
        longNames.CheckedChanged += (_, __) => { if (!loading) app.SetDescriptiveNames(longNames.Checked); };
        var buttons = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };   // together on one line
        updateButton = MakeButton("", app.InstallUpdate);
        updateButton.Visible = false;
        buttons.Controls.AddRange(new Control[]
        {
            updateButton,
            MakeButton("Export…", ExportSetup), MakeButton("Import…", ImportSetup), MakeButton("Help", ShowHelp),
        });
        bottom.Controls.AddRange(new Control[] { statusLabel, brightLabel, brightness, brightValue, startup, longNames, buttons });

        root.Controls.Add(header, 0, 0);
        root.Controls.Add(middle, 0, 1);
        root.Controls.Add(bottom, 0, 2);
        LayoutPause.Begin(root);
        Controls.Add(root);

        editorTimer.Tick += (_, __) => CatchUp();
        Theme.Follow(this);   // also colours everything added later, such as the editor on the right
        Reload();
        UpdateChanged();
        LayoutPause.End(root);
    }

    int S(float v) => (int)Math.Round(v * s);

    Button MakeButton(string text, Action onClick)
    {
        var b = new Button { Text = text, AutoSize = true, Margin = new Padding(S(3)), Padding = new Padding(S(4), 0, S(4), 0) };
        b.Click += (_, __) => onClick();
        return b;
    }

    /// <summary>Gives a part that is there all the time its name, now and whenever "Descriptive names" is switched.</summary>
    T Named<T>(T c, string standard, string descriptive) where T : Control
    {
        var size = c.Size;
        void Set()
        {
            c.Text = Names.Of(standard, descriptive);
            if (c is Button) c.Size = size;   // a button grows with its text but never shrinks back by itself
        }
        named.Add(Set);
        Set();
        return c;
    }

    // ---- Called by TrayApp --------------------------------------------------

    /// <summary>A newer version was found, or is being installed.</summary>
    public void UpdateChanged()
    {
        updateButton.Text = app.UpdateText;
        updateButton.Enabled = !app.Updating;
        updateButton.Visible = app.UpdateName != null;
    }

    /// <summary>"Descriptive names" was switched: names everything again. The editors are made again.</summary>
    public void NamesChanged()
    {
        SuspendLayout();
        ForgetEditors();
        if (keyPanel != null)
        {
            if (keyPanel == shownPanel) shownPanel = null;
            lookPreview.Image?.Dispose();
            keyPanel.Dispose();
            keyPanel = null;
            lookPreview = null;
        }
        LayoutPause.Begin(this);
        foreach (var set in named) set();
        SyncNames();
        UpdateStatus();
        UpdatePageBar();
        SyncDarkMode();
        LayoutPause.End(this);
        ShowEditor();
        view.Invalidate();
        ResumeLayout();
    }

    void SyncNames()
    {
        loading = true;
        longNames.Checked = app.Cfg.DescriptiveNames;
        loading = false;
    }

    public void Reload()
    {
        ClearPreviews();
        SyncBrightness();
        SyncNames();
        SyncDarkMode();
        UpdatePageBar();
        UpdateStatus();
        view.Selected = selected;
        ForgetEditors();
        ShowEditor();
    }

    public void OnPageChanged()
    {
        ClearPreviews();
        UpdatePageBar();
        view.Invalidate();
        if ((int)selected > 5) return;
        // Presses on the deck come first: the editor follows a moment later, once when pages are flipped quickly, and
        // not at all while the window is closed.
        editorBehind = true;
        editorTimer.Stop();
        if (Visible) editorTimer.Start();
    }

    void CatchUp()
    {
        editorTimer.Stop();
        if (!editorBehind || !Visible) return;
        // A question or file chooser is open: its answer is meant for the key the editor shows now.
        if (!Native.IsWindowEnabled(Handle)) { editorTimer.Start(); return; }
        ShowEditor();
    }

    protected override void OnVisibleChanged(EventArgs e)
    {
        if (Visible) CatchUp();
        base.OnVisibleChanged(e);
    }

    public void KeysChanged()
    {
        ClearPreviews();
        view.Invalidate();
        if (keySlot != null) UpdatePreview(keySlot);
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
        darkMode.Items.Clear();
        foreach (var c in Theme.Choices) darkMode.Items.Add(c.Name);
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
            statusLabel.Text = Names.Of("● Connected", "● Deck connected") + (m != null ? ": " + m.Name + (m.Tested ? "" : Names.Of(" (untested)", " (not tested with DeckPad)")) : "");
            statusLabel.ForeColor = Theme.Good;
        }
        else
        {
            statusLabel.Text = Names.Of("● Not connected", "● Deck not found. Plug it in; DeckPad keeps looking.");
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
        if (disposing)
        {
            ClearPreviews();
            editorTimer.Dispose();
        }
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
        if (c == selected && shownPanel != null) return;   // already showing it: don't rebuild on every knob click
        selected = c;
        view.Selected = c;
        ShowEditor();
    }

    // ---- Pages ------------------------------------------------------------------

    void UpdatePageBar()
    {
        int n = app.Cfg.Pages.Count;
        pageLabel.Text = app.PageTitle;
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
        ForgetEditors();   // "Go to page ..." lists have one page more
        ShowEditor();
        if (noSwitcher && Names.Descriptive)
            MessageBox.Show(this, "Page added. To switch pages on the deck, set a button or knob to \"" + PageAction + "\".", "DeckPad", MessageBoxButtons.OK, MessageBoxIcon.Information);
    }

    void RenamePage()
    {
        var page = app.CurrentPage;   // the deck can switch pages while the question is open
        string name = Microsoft.VisualBasic.Interaction.InputBox(Names.Of("Name:", "Name for this page:"), "Rename page", page.Name);
        if (string.IsNullOrWhiteSpace(name)) return;
        page.Name = name.Trim();
        app.ConfigChanged();
        UpdatePageBar();
        ShowKeyPage();
    }

    void DeletePage()
    {
        if (app.Cfg.Pages.Count <= 1) return;
        var page = app.CurrentPage;   // the deck can switch pages while the question is open
        if (MessageBox.Show(this, Names.Of($"Delete page \"{page.Name}\"?", $"Delete page \"{page.Name}\" and its 6 keys?"), "Delete page", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        int at = app.Cfg.Pages.IndexOf(page);
        if (at < 0) return;
        int shown = app.PageIndex > at ? app.PageIndex - 1 : app.PageIndex;
        app.Cfg.Pages.RemoveAt(at);
        app.ConfigChanged();
        app.SetPage(Math.Min(shown, app.Cfg.Pages.Count - 1));
        ForgetEditors();   // "Go to page ..." lists have one page less
        ShowEditor();
    }

    // ---- Editor ---------------------------------------------------------------------

    static string PageAction => Actions.OptionName(Actions.Types, "page");

    static string TitleOf(DeckControl c) => c switch
    {
        DeckControl.Key1 => Names.Of("Key 1", "Screen key 1 (top left)"),
        DeckControl.Key2 => Names.Of("Key 2", "Screen key 2 (top middle)"),
        DeckControl.Key3 => Names.Of("Key 3", "Screen key 3 (top right)"),
        DeckControl.Key4 => Names.Of("Key 4", "Screen key 4 (bottom left)"),
        DeckControl.Key5 => Names.Of("Key 5", "Screen key 5 (bottom middle)"),
        DeckControl.Key6 => Names.Of("Key 6", "Screen key 6 (bottom right)"),
        DeckControl.ButtonLeft => "Left button",
        DeckControl.ButtonMiddle => "Middle button",
        DeckControl.ButtonRight => "Right button",
        DeckControl.KnobBig => Names.Of("Big knob", "Big knob (top)"),
        DeckControl.KnobLeft => Names.Of("Left knob", "Small knob (left)"),
        _ => Names.Of("Right knob", "Small knob (right)"),
    };

    void ShowEditor()
    {
        editorTimer.Stop();
        editorBehind = false;
        editor.SuspendLayout();
        FlowLayoutPanel panel;
        int i = (int)selected;
        if (i <= 5)
        {
            bool fresh = keyPanel == null;
            if (fresh) keyPanel = BuildKey();
            var slot = app.CurrentPage.Keys[i];
            if (slot != keySlot) BindKey(slot, i);
            ShowKeyPage();
            if (fresh) AddPanel(keyPanel);
            panel = keyPanel;
        }
        else if (!otherPanels.TryGetValue(selected, out panel))
        {
            panel = Column();
            panel.Controls.Add(Title(TitleOf(selected)));
            if (i <= 8) BuildButton(panel, i - 6);
            else BuildKnob(panel, i - 9);
            otherPanels[selected] = panel;
            AddPanel(panel);
        }
        if (panel != shownPanel)
        {
            if (shownPanel != null) shownPanel.Visible = false;
            panel.Visible = true;
            shownPanel = panel;
        }
        editor.ResumeLayout();
        editor.AutoScrollPosition = Point.Empty;
    }

    void AddPanel(FlowLayoutPanel panel)
    {
        LayoutPause.Begin(panel);   // colouring the parts would lay everything out again for each of them
        editor.Controls.Add(panel);
        LayoutPause.End(panel);
    }

    /// <summary>After the setup or the number of pages changed: fill in or make the editors again when next shown.</summary>
    void ForgetEditors()
    {
        keySlot = null;
        foreach (var panel in otherPanels.Values)
        {
            if (panel == shownPanel) shownPanel = null;
            panel.Dispose();
        }
        otherPanels.Clear();
    }

    Label Title(string text) => new Label { Text = text, AutoSize = true, Font = new Font(Font.FontFamily, Font.Size + 4, FontStyle.Bold), Margin = new Padding(0, 0, 0, S(2)) };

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

    FlowLayoutPanel BuildKey()
    {
        var col = Column();
        col.Controls.Add(keyTitle = Title(""));
        col.Controls.Add(keyNote = Note(""));
        keyNote.Visible = Names.Descriptive;
        keyAction = new ActionEditor(app, s);
        keyAction.Changed += (_, __) =>
        {
            var slot = keySlot;
            if (slot.Icon.Auto || Config.HasOldStarterLook(slot)) slot.Icon = Actions.AutoIcon(slot.Action, slot.Icon);
            KeyChanged(keyIndex);
            SyncLook(slot);
        };
        col.Controls.Add(Group(Names.Of("Action", "When this key is pressed"), keyAction));
        col.Controls.Add(Group(Names.Of("Appearance", "How the key looks"), BuildLook()));
        return col;
    }

    /// <summary>Fills the key editor in for this key.</summary>
    void BindKey(KeySlot slot, int idx)
    {
        keySlot = slot;
        keyIndex = idx;
        keyTitle.Text = TitleOf((DeckControl)idx);
        keyAction.Bind(slot.Action);
        SyncLook(slot);
    }

    void ShowKeyPage()
    {
        if (keyNote == null) return;
        int page = app.Cfg.Pages.FindIndex(p => p.Keys.Contains(keySlot));
        if (page >= 0) keyNote.Text = $"Part of page {page + 1} ({app.Cfg.Pages[page].Name}). Each page has its own 6 keys.";
    }

    Control BuildLook()
    {
        var grid = new TableLayoutPanel { AutoSize = true, ColumnCount = 2, RowCount = 1, Margin = Padding.Empty };
        lookPreview = new PictureBox { Size = new Size(S(96), S(96)), SizeMode = PictureBoxSizeMode.Zoom, Margin = new Padding(0, S(4), S(12), 0) };

        var right = Column();
        right.Controls.Add(new Label { Text = Names.Of("Label:", "Words on the key (leave empty for none):"), AutoSize = true });
        labelBox = new TextBox { Width = S(210), };
        labelBox.TextChanged += (_, __) =>
        {
            if (loading) return;
            var slot = keySlot;
            slot.Icon.Label = labelBox.Text;
            slot.Icon.Auto = false;
            KeyChanged(keyIndex);
            UpdatePreview(slot);
        };
        right.Controls.Add(labelBox);

        var row1 = Row();
        row1.Controls.Add(MakeButton("Symbol…", () =>
        {
            var slot = keySlot;
            using var dlg = new SymbolPicker(s);
            if (dlg.ShowDialog(this) != DialogResult.OK) return;
            slot.Icon.Symbol = dlg.Chosen;
            slot.Icon.Image = "";
            slot.Icon.Auto = false;
            KeyChanged(keyIndex);
            SyncLook(slot);
        }));
        row1.Controls.Add(MakeButton("Picture…", () => PickPicture(keySlot)));
        programIconButton = MakeButton(Names.Of("App icon", "Program's icon"), () =>
        {
            var slot = keySlot;
            string name = ProgramIcons.Save(slot.Action.Target);
            if (name.Length == 0) { MessageBox.Show(this, Names.Of("No icon found.", "Couldn't get an icon from that program."), "DeckPad"); return; }
            slot.Icon.Image = name;
            slot.Icon.Symbol = "";
            slot.Icon.Auto = false;
            KeyChanged(keyIndex);
            SyncLook(slot);
        });
        row1.Controls.Add(programIconButton);
        right.Controls.Add(row1);

        var row2 = Row();
        row2.Controls.Add(MakeButton(Names.Of("No icon", "No symbol or picture"), () =>
        {
            var slot = keySlot;
            slot.Icon.Symbol = "";
            slot.Icon.Image = "";
            slot.Icon.Auto = false;
            KeyChanged(keyIndex);
            SyncLook(slot);
        }));
        row2.Controls.Add(MakeButton(Names.Of("Auto", "Automatic"), () =>
        {
            var slot = keySlot;
            slot.Icon = Actions.AutoIcon(slot.Action, slot.Icon);
            KeyChanged(keyIndex);
            SyncLook(slot);
        }));
        right.Controls.Add(row2);

        right.Controls.Add(new Label { Text = Names.Of("Background:", "Background colour:"), AutoSize = true, Margin = new Padding(0, S(6), 0, 0) });
        AddSwatches(right, Palette, () => Colors.Parse(keySlot.Icon.Back, Color.Black), hex => { keySlot.Icon.Back = hex; KeyChanged(keyIndex); UpdatePreview(keySlot); });
        right.Controls.Add(new Label { Text = Names.Of("Text:", "Text colour:"), AutoSize = true, Margin = new Padding(0, S(6), 0, 0) });
        AddSwatches(right, TextPalette, () => Colors.Parse(keySlot.Icon.Fore, Color.White), hex => { keySlot.Icon.Fore = hex; KeyChanged(keyIndex); UpdatePreview(keySlot); });

        grid.Controls.Add(lookPreview, 0, 0);
        grid.Controls.Add(right, 1, 0);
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

    void PickPicture(KeySlot slot)
    {
        using var dlg = new OpenFileDialog { Title = Names.Of("Picture", "Choose a picture for this key"), Filter = "Pictures|*.png;*.jpg;*.jpeg;*.bmp;*.gif;*.ico" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            using (var test = Image.FromFile(dlg.FileName)) { }   // make sure it is a picture Windows can read
            slot.Icon.Image = Store.AddImage(dlg.FileName);
            slot.Icon.Symbol = "";
            slot.Icon.Auto = false;
            KeyChanged(keyIndex);
            SyncLook(slot);
        }
        catch (Exception ex) { MessageBox.Show(this, Names.Of("Picture not supported:\n", "Couldn't use that picture:\n") + ex.Message, "DeckPad"); }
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
        if (Names.Descriptive) col.Controls.Add(Note("This button has no screen. It does the same thing on every page."));
        var actionEditor = new ActionEditor(app, s);
        actionEditor.Bind(app.Cfg.Buttons[b]);
        actionEditor.Changed += (_, __) => { view.Invalidate(); app.ConfigChanged(); };
        col.Controls.Add(Group(Names.Of("Action", "When this button is pressed"), actionEditor));
    }

    void BuildKnob(FlowLayoutPanel col, int k)
    {
        var knob = app.Cfg.Knobs[k];
        if (Names.Descriptive) col.Controls.Add(Note("The knob does the same thing on every page. Under each turn, \"Each click\" sets how much one click of the knob does."));

        var presetBox = new PickBox { Width = S(340) };
        foreach (var p in Presets.All) presetBox.Items.Add(p.Name);
        presetBox.Items.Add(Names.Of("Custom", "Custom (set each part below)"));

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
        col.Controls.Add(Group(Names.Of("Preset", "Quick setup"), presetBox));
        col.Controls.Add(Group(Names.Of("Turn left", "Turn left (anticlockwise)"), turnLeft));
        col.Controls.Add(Group(Names.Of("Turn right", "Turn right (clockwise)"), turnRight));
        col.Controls.Add(Group(Names.Of("Press", "Press the knob"), press));
    }

    // ---- Export / import / help ---------------------------------------------------------

    void ExportSetup()
    {
        using var dlg = new SaveFileDialog { Title = Names.Of("Export", "Export this setup"), Filter = "DeckPad setup (*.deckpad)|*.deckpad", FileName = "My deck setup.deckpad" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        try
        {
            Store.Export(app.Cfg, dlg.FileName);
            MessageBox.Show(this, Names.Of("Exported.",
                "Exported.\n\nTo use it on another computer, open DeckPad there and choose \"Import…\". " +
                "Or put the file next to DeckPad.exe before DeckPad is started there for the first time."), "DeckPad", MessageBoxButtons.OK, MessageBoxIcon.Information);
        }
        catch (Exception ex) { MessageBox.Show(this, Names.Of("Export failed:\n", "Couldn't export:\n") + ex.Message, "DeckPad", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    void ImportSetup()
    {
        using var dlg = new OpenFileDialog { Title = Names.Of("Import", "Import a setup"), Filter = "DeckPad setup (*.deckpad)|*.deckpad" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        if (MessageBox.Show(this, Names.Of("Replace current setup?", "Replace your current setup with the one in this file?"), "Import", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        try { app.ReplaceConfig(Store.Import(dlg.FileName)); }
        catch (Exception ex) { MessageBox.Show(this, Names.Of("Import failed:\n", "Couldn't import that file:\n") + ex.Message, "DeckPad", MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    }

    void ShowHelp()
    {
        string text = "DeckPad " + Program.Version + "\n\n" + Names.Of(
            "• Click a control to edit it. Changes save automatically.\n" +
            "• Keys are per page. Buttons and knobs are shared.\n" +
            "• Closing the window keeps DeckPad running.\n" +
            "• Quit: right-click the tray icon.\n\n" +
            "Settings: " + Store.Dir,
            "• Click a key, button or knob in the picture, then choose what it does. Changes save straight away.\n" +
            "• Screen keys belong to a page. Add pages for more keys, and set a button or knob to \"" + PageAction + "\".\n" +
            "• Buttons and knobs do the same thing on every page.\n" +
            "• Closing this window keeps DeckPad running in the background, so the deck keeps working. " +
            "To come back here, open DeckPad from the Start menu.\n" +
            "• To quit, right-click the DeckPad icon by the clock (it may be under the ^ arrow). " +
            "To remove it, use Settings > Apps.\n" +
            "• If something isn't working, click \"Copy report\" and paste it into a message to whoever gave you the deck. " +
            "Your name, what you typed and the deck's serial number are left out.\n\n" +
            "Your settings are kept in:\n" + Store.Dir);
        using var f = new HelpForm(app, text);
        f.ShowDialog(this);
    }
}

/// <summary>Grid of the built-in symbols.</summary>
internal sealed class SymbolPicker : Form
{
    readonly Font glyphFont = new Font(Symbols.FontName, 20f);
    public string Chosen { get; private set; }

    public SymbolPicker(float s)
    {
        Text = Names.Of("Symbol", "Choose a symbol");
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
