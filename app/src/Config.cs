using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Web.Script.Serialization;

namespace DeckPad;

// ---- Settings model (saved as plain JSON) -------------------------------------

public sealed class ActionSpec
{
    /// <summary>none, app, folder, website, hotkey, text, system, page, scroll, brightness, command</summary>
    public string Type { get; set; } = "none";
    /// <summary>Path, web address, shortcut, text, command, or the chosen option.</summary>
    public string Target { get; set; } = "";
    /// <summary>Extra program options (for "app").</summary>
    public string Args { get; set; } = "";
    /// <summary>Hide the window (for "command").</summary>
    public bool Hidden { get; set; }
    /// <summary>For "app": the next press closes the window this press opened (see OpenedWindows).</summary>
    public bool SecondPressCloses { get; set; }
    /// <summary>
    /// How much one knob click (or brightness press) does, or the first level of a brightness "Toggle". Unit in
    /// Actions.StepInfo. 0 = the usual amount, -1 = zero (see Actions.Step and Actions.ToggleLevels).
    /// </summary>
    public int Step { get; set; }
    /// <summary>The second level of a brightness "Toggle" (see Actions.ToggleLevels). 0 = usual, -1 = zero.</summary>
    public int Level { get; set; }

    public static ActionSpec Of(string type, string target = "") => new ActionSpec { Type = type, Target = target };
    public ActionSpec Clone() => (ActionSpec)MemberwiseClone();
}

public sealed class IconSpec
{
    /// <summary>True while the look follows the action automatically.</summary>
    public bool Auto { get; set; } = true;
    public string Label { get; set; } = "";
    public string Symbol { get; set; } = "";
    /// <summary>File name inside the icons folder.</summary>
    public string Image { get; set; } = "";
    public string Back { get; set; } = "#202020";
    public string Fore { get; set; } = "#FFFFFF";

    public IconSpec Clone() => (IconSpec)MemberwiseClone();
}

public sealed class KeySlot
{
    public ActionSpec Action { get; set; } = new ActionSpec();
    public IconSpec Icon { get; set; } = new IconSpec();
}

public sealed class KnobSlot
{
    public ActionSpec Left { get; set; } = new ActionSpec();
    public ActionSpec Right { get; set; } = new ActionSpec();
    public ActionSpec Press { get; set; } = new ActionSpec();
}

public sealed class Page
{
    public string Name { get; set; } = "Page";
    public List<KeySlot> Keys { get; set; } = new List<KeySlot>();
}

public sealed class Config
{
    /// <summary>
    /// What Brightness (and the other brightness levels) mean. 4: the slider as BrightnessCurve reads it now. 3: the
    /// same, but slider 30-100 ran up to deck level 100. 2: the 2026-12-06 lightness curve. 1: the deck's own level.
    /// </summary>
    public int Version { get; set; } = 4;
    public const int UsualBrightness = 80;
    public int Brightness { get; set; } = UsualBrightness;
    /// <summary>The brightness before "Toggle, screen on / off" turned the screen off, to turn it back on at. -1 = none.</summary>
    public int DimmedFrom { get; set; } = -1;
    public bool TrayHintShown { get; set; }
    /// <summary>DeckPad's own windows: "system" (same as Windows), "on" or "off". See Theme.</summary>
    public string DarkMode { get; set; } = "system";
    /// <summary>Longer names for the settings (see Names).</summary>
    public bool DescriptiveNames { get; set; }
    /// <summary>Look for a new version once a day (see Updater).</summary>
    public bool CheckUpdates { get; set; } = true;
    public List<Page> Pages { get; set; } = new List<Page>();
    /// <summary>Plain buttons: left, middle, right. The same on every page.</summary>
    public List<ActionSpec> Buttons { get; set; } = new List<ActionSpec>();
    /// <summary>Knobs: big (top), small left, small right. The same on every page.</summary>
    public List<KnobSlot> Knobs { get; set; } = new List<KnobSlot>();

    public IEnumerable<IconSpec> AllIcons() => Pages.SelectMany(p => p.Keys).Select(k => k.Icon);

    IEnumerable<ActionSpec> AllActions() => Pages.SelectMany(p => p.Keys).Select(k => k.Action)
        .Concat(Buttons).Concat(Knobs.SelectMany(k => new[] { k.Left, k.Right, k.Press }));

    public void Normalize()
    {
        Pages ??= new List<Page>();
        Pages.RemoveAll(p => p == null);
        if (Pages.Count == 0) Pages.Add(new Page { Name = "Page 1" });
        foreach (var p in Pages)
        {
            p.Name = string.IsNullOrWhiteSpace(p.Name) ? "Page" : p.Name.Trim();
            p.Keys ??= new List<KeySlot>();
            p.Keys.RemoveAll(k => k == null);
            while (p.Keys.Count < 6) p.Keys.Add(new KeySlot());
            if (p.Keys.Count > 6) p.Keys.RemoveRange(6, p.Keys.Count - 6);
            foreach (var k in p.Keys)
            {
                k.Action ??= new ActionSpec();
                k.Icon ??= new IconSpec();
                k.Icon.Image = SafeName(k.Icon.Image);
            }
        }
        Buttons ??= new List<ActionSpec>();
        for (int i = 0; i < Buttons.Count; i++) Buttons[i] ??= new ActionSpec();
        while (Buttons.Count < 3) Buttons.Add(new ActionSpec());
        if (Buttons.Count > 3) Buttons.RemoveRange(3, Buttons.Count - 3);
        Knobs ??= new List<KnobSlot>();
        for (int i = 0; i < Knobs.Count; i++) Knobs[i] ??= new KnobSlot();
        while (Knobs.Count < 3) Knobs.Add(new KnobSlot());
        if (Knobs.Count > 3) Knobs.RemoveRange(3, Knobs.Count - 3);
        foreach (var k in Knobs) { k.Left ??= new ActionSpec(); k.Right ??= new ActionSpec(); k.Press ??= new ActionSpec(); }
        // keep the deck as bright as it was
        if (Version < 2) Brightness = BrightnessCurve.FromDeck(Brightness);
        else if (Version < 3) Brightness = BrightnessCurve.FromVersion2(Brightness);
        else if (Version < 4)
        {
            Brightness = BrightnessCurve.FromVersion3(Brightness);
            if (DimmedFrom > 0) DimmedFrom = BrightnessCurve.FromVersion3(DimmedFrom);
            foreach (var a in AllActions().Where(a => a.Type == "brightness" && a.Target == "toggle"))
            {
                if (a.Step > 0) a.Step = BrightnessCurve.FromVersion3(a.Step);
                if (a.Level > 0) a.Level = BrightnessCurve.FromVersion3(a.Level);
            }
        }
        if (Version < 4) Version = 4;
        Brightness = Math.Max(0, Math.Min(100, Brightness));   // 0 = keys show nothing
        DimmedFrom = Math.Max(-1, Math.Min(100, DimmedFrom));
        if (DarkMode != "on" && DarkMode != "off") DarkMode = "system";
    }

    static string SafeName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        try { return Path.GetFileName(name.Trim()); } catch { return ""; }
    }

    static List<KeySlot> starters;

    /// <summary>
    /// True when a key still has the name and symbol of a starter key ("Browser" with a globe) but does something else
    /// now. Its look should then follow the new action, as it does for a key that started empty.
    /// </summary>
    public static bool HasOldStarterLook(KeySlot slot)
    {
        starters ??= Defaults().Pages.SelectMany(p => p.Keys).ToList();
        return string.IsNullOrEmpty(slot.Icon.Image) && starters.Any(d => d.Icon.Label == slot.Icon.Label && d.Icon.Symbol == slot.Icon.Symbol
            && (d.Action.Type != slot.Action.Type || !string.Equals(d.Action.Target, slot.Action.Target, StringComparison.OrdinalIgnoreCase)));
    }

    static KeySlot Key(string type, string target, string label, string symbol, string back) => new KeySlot
    {
        Action = ActionSpec.Of(type, target),
        Icon = new IconSpec { Auto = false, Label = label, Symbol = symbol, Back = back },
    };

    public static Config Defaults()
    {
        var c = new Config();
        c.Pages.Add(new Page
        {
            Name = "Main",
            Keys =
            {
                Key("website", "https://www.google.com", "Browser", "Globe", "#1565C0"),
                Key("app", "explorer.exe", "Files", "Folder", "#EF6C00"),
                Key("app", "calc.exe", "Calculator", "Calculator", "#37474F"),
                Key("hotkey", "Win+Shift+S", "Screenshot", "Camera", "#6A1B9A"),
                Key("hotkey", "Win+D", "Desktop", "Monitor", "#2E7D32"),
                Key("system", "lock", "Lock PC", "Lock", "#C62828"),
            },
        });
        c.Pages.Add(new Page
        {
            Name = "Extras",
            Keys =
            {
                Key("app", "ms-settings:", "Settings", "Settings", "#455A64"),
                Key("app", "taskmgr.exe", "Task Mgr", "Activity", "#00838F"),
                Key("hotkey", "Win+OemPeriod", "Emoji", "Emoji", "#AD1457"),
                Key("hotkey", "Win+V", "Clipboard", "Clipboard", "#283593"),
                Key("hotkey", "Ctrl+C", "Copy", "Copy", "#4E342E"),
                Key("hotkey", "Ctrl+V", "Paste", "Paste", "#4E342E"),
            },
        });
        c.Buttons.Add(ActionSpec.Of("page", "prev"));
        c.Buttons.Add(ActionSpec.Of("system", "micmute"));
        c.Buttons.Add(ActionSpec.Of("page", "next"));
        c.Knobs.Add(Presets.Make("volume"));
        c.Knobs.Add(Presets.Make("music"));
        c.Knobs.Add(Presets.Make("scroll"));
        c.Normalize();
        return c;
    }
}

// ---- Loading, saving, sharing -----------------------------------------------------

internal static class Store
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "DeckPad");
    public static string IconsDir => Path.Combine(Dir, "icons");
    public static string ConfigPath => Path.Combine(Dir, "config.json");
    public static readonly string[] ImageExtensions = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".ico" };

    static string BackupPath => Path.Combine(Dir, "config.backup.json");
    static string TempPath => ConfigPath + ".tmp";

    /// <summary>readFailed: settings existed but none of the copies could be read, so defaults are in use.</summary>
    public static Config Load(out bool firstRun, out bool readFailed)
    {
        Directory.CreateDirectory(IconsDir);
        readFailed = false;
        firstRun = !File.Exists(ConfigPath) && !File.Exists(BackupPath) && !File.Exists(TempPath);
        Config c = null;
        if (!firstRun)
        {
            foreach (var path in new[] { ConfigPath, BackupPath, TempPath })
            {
                if (!File.Exists(path)) continue;
                try
                {
                    c = FromJson(File.ReadAllText(path));
                    if (path != ConfigPath) Log.Write("Settings recovered from " + Path.GetFileName(path));
                    break;
                }
                catch (Exception ex) { Log.Write($"Settings file {Path.GetFileName(path)} could not be read: {ex.Message}"); }
            }
            if (c == null)
            {
                readFailed = true;
                Log.Write("No readable settings, starting fresh");
                try { File.Copy(ConfigPath, Path.Combine(Dir, $"config.broken-{DateTime.Now:yyyyMMdd-HHmmss}.json"), true); } catch { }
            }
        }
        else
        {
            // A setup file shipped next to DeckPad.exe is used on the very first start.
            try
            {
                string seed = Directory.GetFiles(AppDomain.CurrentDomain.BaseDirectory, "*.deckpad").OrderBy(f => f).FirstOrDefault();
                if (seed != null) { c = Import(seed); Log.Write("First start: loaded " + seed); }
            }
            catch (Exception ex) { Log.Write("Could not load the setup file next to DeckPad: " + ex.Message); }
        }
        c ??= Config.Defaults();
        c.Normalize();
        return c;
    }

    public static void Save(Config c)
    {
        Directory.CreateDirectory(Dir);
        File.WriteAllText(TempPath, ToJson(c), new UTF8Encoding(false));
        if (!File.Exists(ConfigPath)) { File.Move(TempPath, ConfigPath); return; }
        // Swap in one step; the previous version is kept as config.backup.json. There is never a moment with no settings file.
        try { File.Replace(TempPath, ConfigPath, BackupPath, true); }
        catch (IOException) { File.Copy(TempPath, ConfigPath, true); File.Delete(TempPath); }   // drives that can't Replace
    }

    public static string ToJson(Config c) => Pretty(new JavaScriptSerializer().Serialize(c));

    static Config FromJson(string json)
    {
        var c = new JavaScriptSerializer().Deserialize<Config>(json) ?? throw new InvalidDataException("Empty settings");
        c.Normalize();
        return c;
    }

    /// <summary>Saves the whole setup, including key pictures, into one .deckpad file (a zip).</summary>
    public static void Export(Config c, string file)
    {
        if (File.Exists(file)) File.Delete(file);
        using var zip = ZipFile.Open(file, ZipArchiveMode.Create);
        var entry = zip.CreateEntry("config.json");
        using (var w = new StreamWriter(entry.Open(), new UTF8Encoding(false))) w.Write(ToJson(c));
        foreach (var name in c.AllIcons().Select(i => i.Image).Where(n => n.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            string p = Path.Combine(IconsDir, name);
            if (File.Exists(p)) zip.CreateEntryFromFile(p, "icons/" + name);
        }
    }

    public static Config Import(string file)
    {
        using var zip = ZipFile.OpenRead(file);
        var entry = zip.GetEntry("config.json") ?? throw new InvalidDataException("This file is not a DeckPad setup.");
        Config c;
        using (var r = new StreamReader(entry.Open())) c = FromJson(r.ReadToEnd());

        Directory.CreateDirectory(IconsDir);
        var renamed = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var e in zip.Entries)
        {
            if (!e.FullName.StartsWith("icons/", StringComparison.OrdinalIgnoreCase) || e.Length <= 0 || e.Length > 5_000_000) continue;
            string name = Path.GetFileName(e.FullName);
            string ext = Path.GetExtension(name).ToLowerInvariant();
            if (!ImageExtensions.Contains(ext)) continue;
            string fresh = "img-" + Guid.NewGuid().ToString("N").Substring(0, 12) + ext;
            e.ExtractToFile(Path.Combine(IconsDir, fresh));
            renamed[name] = fresh;
        }
        foreach (var icon in c.AllIcons())
            icon.Image = renamed.TryGetValue(icon.Image, out var n) ? n : "";
        return c;
    }

    /// <summary>
    /// Saves a picture into the icons folder as a PNG no bigger than 256x256 (keys are 64x64), so photos stay
    /// small and every picture fits in a saved setup. Returns the new file name.
    /// </summary>
    public static string AddImage(string sourceFile)
    {
        Directory.CreateDirectory(IconsDir);
        string name = "img-" + Guid.NewGuid().ToString("N").Substring(0, 12) + ".png";
        using var src = System.Drawing.Image.FromFile(sourceFile);
        const int max = 256;
        double scale = Math.Min(1.0, Math.Min((double)max / src.Width, (double)max / src.Height));
        int w = Math.Max(1, (int)Math.Round(src.Width * scale)), h = Math.Max(1, (int)Math.Round(src.Height * scale));
        using var bmp = new System.Drawing.Bitmap(w, h, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
        using (var g = System.Drawing.Graphics.FromImage(bmp))
        {
            g.InterpolationMode = System.Drawing.Drawing2D.InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
            g.DrawImage(src, 0, 0, w, h);
        }
        bmp.Save(Path.Combine(IconsDir, name), System.Drawing.Imaging.ImageFormat.Png);
        return name;
    }

    /// <summary>Deletes pictures no key uses any more.</summary>
    public static void CleanIcons(Config c)
    {
        try
        {
            var used = new HashSet<string>(c.AllIcons().Select(i => i.Image), StringComparer.OrdinalIgnoreCase);
            foreach (var f in Directory.GetFiles(IconsDir))
                if (!used.Contains(Path.GetFileName(f))) File.Delete(f);
        }
        catch (Exception ex) { Log.Write("Icon clean-up: " + ex.Message); }
    }

    static string Pretty(string json)
    {
        var sb = new StringBuilder();
        int indent = 0;
        bool inString = false;
        for (int i = 0; i < json.Length; i++)
        {
            char ch = json[i];
            if (inString)
            {
                sb.Append(ch);
                if (ch == '\\' && i + 1 < json.Length) sb.Append(json[++i]);
                else if (ch == '"') inString = false;
                continue;
            }
            switch (ch)
            {
                case '"': inString = true; sb.Append(ch); break;
                case '{':
                case '[':
                    if (i + 1 < json.Length && (json[i + 1] == '}' || json[i + 1] == ']')) { sb.Append(ch).Append(json[++i]); break; }
                    sb.Append(ch).Append("\r\n").Append(' ', ++indent * 2);
                    break;
                case '}':
                case ']': sb.Append("\r\n").Append(' ', --indent * 2).Append(ch); break;
                case ',': sb.Append(ch).Append("\r\n").Append(' ', indent * 2); break;
                case ':': sb.Append(": "); break;
                default: sb.Append(ch); break;
            }
        }
        return sb.ToString();
    }
}
