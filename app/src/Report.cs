using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows.Forms;

namespace DeckPad;

/// <summary>
/// The text behind "Copy report": versions, the deck, the error and the last lines of the log. The user pastes it into a
/// message, so it must not hold anything private: no names, no serial number and nothing they set up or typed.
/// </summary>
internal static class Report
{
    const int LogLines = 40, MaxLine = 300;

    public static string Build(TrayApp app, Exception error = null)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"DeckPad {Program.Version} report, {DateTime.Now:yyyy-MM-dd HH:mm}");
        sb.AppendLine($"Windows {Environment.OSVersion.Version}, {(Environment.Is64BitProcess ? "64" : "32")}-bit");
        try { if (app != null) sb.Append(app.Diagnostics()); }
        catch (Exception ex) { sb.AppendLine("Deck: " + ex.Message); }
        if (error != null) sb.AppendLine().AppendLine("Error:").AppendLine(error.ToString());
        sb.AppendLine().AppendLine("Log:");
        foreach (var line in LastLogLines()) sb.AppendLine(line);
        return Clean(sb.ToString(), app?.Deck.Serial);
    }

    static IEnumerable<string> LastLogLines()
    {
        string[] all;
        try { all = File.ReadAllLines(Log.FilePath); }
        catch (Exception ex) { return new[] { "(" + ex.GetType().Name + ")" }; }
        // Only lines DeckPad itself began, and the call lists of errors. Anything else is the rest of a message that ran
        // over several lines, and may be a piece of what someone set up.
        var own = all.Where(l => Regex.IsMatch(l, @"^\d{4}-\d\d-\d\d \d\d:\d\d:\d\d  |^   \S+ \S+\.\S+\(")).ToList();
        return own.Skip(Math.Max(0, own.Count - LogLines));
    }

    /// <summary>Takes out everything private.</summary>
    public static string Clean(string text, string serial = null)
    {
        const RegexOptions I = RegexOptions.IgnoreCase;
        // What a failed action was set to do (a path, a command, typed text), and settings files quoted in an error.
        text = Regex.Replace(text, @"(Action \w+)(?: failed \((\w+)\):| ').*", m => m.Groups[1].Value + " failed" + (m.Groups[2].Success ? " (" + m.Groups[2].Value + ")" : ""));
        text = Regex.Replace(text, @"(could not be read|Could not load the setup file next to DeckPad|First start: loaded).*", "$1");
        text = Regex.Replace(text, @"(?<=, serial )[^,\r\n]*", "(hidden)");
        text = Regex.Replace(text, @"\\\\\?\\hid#(vid_\w+&pid_\w+)[^\s)]*", "$1", I);
        text = Regex.Replace(text, @"https?://\S+", "(web address)", I);
        text = Regex.Replace(text, @"[^\s'""<>]+@[^\s'""<>]+\.\w+", "(email)");
        text = Regex.Replace(text, @"\b[A-Z]:[\\/]Users[\\/][^\\/""'<>|:*?\r\n]+", "%USERPROFILE%", I);
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        foreach (var (word, instead) in new[] { (home, "%USERPROFILE%"), (serial, "(hidden)"), (Path.GetFileName(home), "(user)"), (Environment.UserName, "(user)"), (Environment.MachineName, "(PC)") })
            if (word?.Length > 1) text = Regex.Replace(text, @"(?<!\w)" + Regex.Escape(word) + @"(?!\w)", instead, I);
        return string.Join("\r\n", text.Replace("\r\n", "\n").Split('\n').Select(l => l.Length > MaxLine ? l.Substring(0, MaxLine) + "…" : l));
    }
}

/// <summary>Shows a report, so it is clear what gets sent, with a button that copies it.</summary>
internal sealed class ReportForm : Form
{
    readonly Label heading;
    readonly TextBox box;

    /// <param name="error">What went wrong, or null when the user asked for the report: then it is copied right away.</param>
    public ReportForm(string report, string error)
    {
        float s = DeviceDpi / 96f;
        int S(float v) => (int)Math.Round(v * s);
        Text = "DeckPad";
        Icon = TrayApp.AppIcon;
        Font = SystemFonts.MessageBoxFont;
        AutoScaleMode = AutoScaleMode.None;
        MinimizeBox = MaximizeBox = false;
        ShowInTaskbar = error != null;
        StartPosition = error != null ? FormStartPosition.CenterScreen : FormStartPosition.CenterParent;
        ClientSize = new Size(S(560), S(400));
        MinimumSize = new Size(S(400), S(300));

        var root = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Padding = new Padding(S(12)) };
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        root.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        heading = new Label { AutoSize = true, MaximumSize = new Size(S(530), S(160)), Margin = new Padding(0, 0, 0, S(8)) };
        box = new TextBox { Multiline = true, ReadOnly = true, WordWrap = false, ScrollBars = ScrollBars.Both, Dock = DockStyle.Fill, Text = report, TabStop = false };
        var row = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.RightToLeft, Dock = DockStyle.Fill, WrapContents = false, Margin = new Padding(0, S(8), 0, 0) };
        var close = new Button { Text = "Close", AutoSize = true, DialogResult = DialogResult.Cancel };
        var copy = new Button { Text = "Copy report", AutoSize = true };
        copy.Click += (_, __) => CopyIt();
        row.Controls.AddRange(new Control[] { close, copy });
        root.Controls.Add(heading, 0, 0);
        root.Controls.Add(box, 0, 1);
        root.Controls.Add(row, 0, 2);
        Controls.Add(root);
        CancelButton = close;
        ActiveControl = copy;
        Theme.Follow(this);

        if (error == null) CopyIt();
        else heading.Text = "Something went wrong in DeckPad:\n" + error + "\n\nClick \"Copy report\" and paste it into a message to whoever gave you the deck.";
    }

    void CopyIt()
    {
        try
        {
            Clipboard.SetText(box.Text);
            heading.Text = Names.Of("Report copied.", "Report copied. Paste it into a message to whoever gave you the deck. This is what it says:");
        }
        catch (Exception ex)
        {
            Log.Write("Copy report: " + ex.Message);
            heading.Text = Names.Of("Copy failed. Select the text and press Ctrl+C.", "Couldn't copy the report. Click in the text, then press Ctrl+A and Ctrl+C.");
        }
    }
}

/// <summary>The Help window: how DeckPad works, the report and updates.</summary>
internal sealed class HelpForm : Form
{
    readonly TrayApp app;
    readonly Button check;

    public HelpForm(TrayApp app, string text)
    {
        this.app = app;
        float s = DeviceDpi / 96f;
        int S(float v) => (int)Math.Round(v * s);
        Text = "DeckPad help";
        Font = SystemFonts.MessageBoxFont;
        AutoScaleMode = AutoScaleMode.None;
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MinimizeBox = MaximizeBox = ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var col = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(S(14)) };
        col.Controls.Add(new Label { Text = text, AutoSize = true, MaximumSize = new Size(S(480), 0), UseMnemonic = false });
        var auto = new CheckBox { Text = Names.Of("Check for updates daily", "Look for a new version once a day"), AutoSize = true, Checked = app.Cfg.CheckUpdates, Margin = new Padding(S(3), S(14), 0, S(10)) };
        auto.CheckedChanged += (_, __) => app.SetCheckUpdates(auto.Checked);
        col.Controls.Add(auto);
        Button Make(string name) => new Button { Text = name, AutoSize = true, Padding = new Padding(S(4), 0, S(4), 0) };
        check = Make("Check for updates");
        check.Click += (_, __) => Check();
        var report = Make("Copy report");
        report.Click += (_, __) => { using var f = new ReportForm(Report.Build(app), null); f.ShowDialog(this); };
        var close = Make("Close");
        close.DialogResult = DialogResult.Cancel;
        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false, Margin = Padding.Empty };
        row.Controls.AddRange(new Control[] { check, report, close });
        col.Controls.Add(row);
        Controls.Add(col);
        CancelButton = close;
        ActiveControl = close;
        Theme.Follow(this);
    }

    void Check()
    {
        check.Enabled = false;
        app.CheckForUpdate(error =>
        {
            if (IsDisposed || !Visible) return;
            check.Enabled = true;
            if (error != null)
                MessageBox.Show(this, Names.Of("Check failed:\n", "Couldn't look for a new version:\n") + error, "DeckPad", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            else if (app.UpdateName == null)
                MessageBox.Show(this, Names.Of("Up to date.", "You have the newest version."), "DeckPad", MessageBoxButtons.OK, MessageBoxIcon.Information);
            else if (MessageBox.Show(this, Names.Of($"DeckPad {app.UpdateName} available. Update now?", $"DeckPad {app.UpdateName} is available. Update now? DeckPad restarts by itself and keeps your setup."),
                "DeckPad", MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes)
            {
                Close();
                app.InstallUpdate();
            }
        });
    }
}
