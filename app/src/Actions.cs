using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using static DeckPad.Native;

namespace DeckPad;

internal interface IActionHost
{
    int PageCount { get; }
    void ChangePage(string how, int count = 1);
    void ChangeBrightness(int delta);
    /// <summary>"Toggle, between two levels": go to whichever of the two is farther from the brightness now.</summary>
    void ToggleBrightness(int first, int second);
    /// <summary>"Toggle, screen on / off": turn the screen off, or back on at the brightness it had.</summary>
    void ToggleScreen();
    void ShowOsd(string text);
    void MicStateChanged(bool muted);
}

internal static class Actions
{
    public static (string Id, string Name)[] Types => new[]
    {
        ("none", Names.Of("None", "Do nothing")),
        ("app", Names.Of("App", "Open a program or file")),
        ("folder", Names.Of("Folder", "Open a folder")),
        ("website", Names.Of("Website", "Open a website")),
        ("hotkey", Names.Of("Hotkey", "Press a keyboard shortcut")),
        ("text", Names.Of("Text", "Type some text")),
        ("system", Names.Of("System", "Media, volume and microphone")),
        ("page", Names.Of("Page", "Switch page")),
        ("scroll", "Scroll"),
        ("brightness", Names.Of("Brightness", "Deck brightness")),
        ("command", Names.Of("Command", "Run a command (advanced)")),
    };

    public static (string Id, string Name)[] SystemOptions => new[]
    {
        ("playpause", "Play / pause"), ("next", "Next track"), ("prev", "Previous track"), ("stop", "Stop"),
        ("volup", "Volume up"), ("voldown", "Volume down"), ("mute", Names.Of("Mute", "Mute / unmute sound")),
        ("micmute", Names.Of("Mute mic", "Mute / unmute microphone")), ("lock", Names.Of("Lock PC", "Lock the computer")),
    };

    public static readonly (string Id, string Name)[] ScrollOptions =
        { ("up", "Scroll up"), ("down", "Scroll down"), ("left", "Scroll left"), ("right", "Scroll right") };

    public static (string Id, string Name)[] BrightnessOptions => new[]
        { ("up", Names.Of("Brightness up", "Brighter")), ("down", Names.Of("Brightness down", "Dimmer")), ("toggle", "Toggle") };

    /// <summary>The two kinds of "Toggle". Each is its own option (Target); the editor shows both under "Toggle".</summary>
    public static (string Id, string Name)[] ToggleModes => new[]
        { ("toggle", Names.Of("Two levels", "Between two levels")), ("onoff", "Screen on / off") };

    public static bool IsToggle(string target) => target is "toggle" or "onoff";

    /// <summary>
    /// The two levels of "Toggle, between two levels", as shown: Step, then Level. Saved like an amount: 0 = the usual
    /// level (10 and 80), -1 = zero (screen off).
    /// </summary>
    public static (int First, int Second) ToggleLevels(ActionSpec a) =>
        (LevelOf(a.Step, 10), LevelOf(a.Level, Config.UsualBrightness));

    static int LevelOf(int saved, int usual) => saved < 0 ? 0 : saved == 0 ? usual : Math.Min(saved, 100);

    public static void SetToggleLevels(ActionSpec a, int first, int second)
    {
        a.Step = Saved(first);
        a.Level = Saved(second);
    }

    public static List<(string Id, string Name)> PageOptions(int pageCount)
    {
        var list = new List<(string, string)> { ("next", "Next page"), ("prev", "Previous page") };
        for (int i = 1; i <= pageCount; i++) list.Add((i.ToString(), Names.Of("Page ", "Go to page ") + i));
        return list;
    }

    public static string OptionName((string Id, string Name)[] options, string id) =>
        options.FirstOrDefault(o => o.Id == id).Name ?? "";

    /// <summary>
    /// For actions one knob click (and, for deck brightness, one press) can do more or less of: the unit shown after
    /// the number, the smallest and largest number, and the usual amount (what one click did before this was
    /// settable). Null for actions that only make sense once, and for "Toggle" (its levels: ToggleLevels).
    /// </summary>
    public static (string Unit, int Min, int Max, int Usual)? StepInfo(ActionSpec a)
    {
        if (a == null) return null;
        string t = (a.Target ?? "").Trim();
        switch (a.Type)
        {
            case "system" when t is "volup" or "voldown": return (Names.Of("%", "% volume"), 1, 20, 2);
            case "system" when t is "next" or "prev": return (Plural(a.Step, "track"), 1, 10, 1);
            case "brightness" when IsToggle(t): return null;
            case "brightness": return (Names.Of("%", "% deck brightness"), 1, 50, 10);
            case "scroll": return (Names.Descriptive ? Plural(a.Step, "mouse-wheel notch", "mouse-wheel notches") : Plural(a.Step, "notch", "notches"), 1, 10, 1);
            case "page" when t is "next" or "prev": return (Plural(a.Step, "page"), 1, 10, 1);
            case "hotkey": return (a.Step > 1 ? "times" : "time", 1, 10, 1);
            default: return null;
        }
    }

    static string Plural(int step, string one, string many = null) => step > 1 ? many ?? one + "s" : one;

    /// <summary>
    /// How much one click of this action does (1 for actions that have no amount). Saved as ActionSpec.Step:
    /// 0 = the usual amount, -1 = zero (only a "Toggle" level can be zero: screen off; see ToggleLevels).
    /// </summary>
    public static int Step(ActionSpec a)
    {
        var info = StepInfo(a);
        if (info == null) return 1;
        if (a.Step < 0) return info.Value.Min;
        return a.Step > 0 ? Math.Max(info.Value.Min, Math.Min(a.Step, info.Value.Max)) : info.Value.Usual;
    }

    /// <summary>Saves a number from the amount box (see Step).</summary>
    public static void SetStep(ActionSpec a, int value) => a.Step = Saved(value);

    static int Saved(int value) => value <= 0 ? -1 : value;

    // ---- Running -------------------------------------------------------------

    public static void Run(ActionSpec a, IActionHost host)
    {
        if (a == null) return;
        string t = (a.Target ?? "").Trim();
        switch (a.Type)
        {
            case "app": if (t.Length > 0) OpenApp(a, t, host); break;
            case "folder": if (t.Length > 0) Open(t, null); break;
            case "website": if (t.Length > 0) Open(Url(t), null); break;
            case "hotkey": for (int i = 0; i < Step(a); i++) Hotkey.Send(t); break;
            case "text": TypeText(a.Target ?? ""); break;
            case "system": RunSystem(t, host, Step(a)); break;
            case "page": host.ChangePage(t, Step(a)); break;
            case "scroll": Scroll(t, Step(a)); break;
            case "brightness" when t == "toggle": host.ToggleBrightness(ToggleLevels(a).First, ToggleLevels(a).Second); break;
            case "brightness" when t == "onoff": host.ToggleScreen(); break;
            case "brightness": host.ChangeBrightness(t == "down" ? -Step(a) : Step(a)); break;
            case "command": if (t.Length > 0) RunCommand(t, a.Hidden); break;
        }
    }

    public static string Url(string t) =>
        t.Contains("://") || t.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase) ? t : "https://" + t;

    /// <summary>Opens the program or file, or, with "Press again to close", closes the window the last press opened.</summary>
    static void OpenApp(ActionSpec a, string target, IActionHost host)
    {
        if (!a.SecondPressCloses) { OpenedWindows.Forget(a); Open(target, a.Args); return; }
        if (OpenedWindows.CloseIfOpen(a, host)) return;
        OpenedWindows.WatchFor(a);
        try { OpenedWindows.Started(a, Open(target, a.Args)); }
        catch { OpenedWindows.Forget(a); throw; }   // nothing opened: don't pick up some other new window
    }

    /// <summary>Opens it. Returns the process Windows started for it, or 0 (none, or an open program was used).</summary>
    static int Open(string target, string args)
    {
        var psi = new ProcessStartInfo(Environment.ExpandEnvironmentVariables(target)) { UseShellExecute = true };
        if (!string.IsNullOrWhiteSpace(args)) psi.Arguments = args;
        try
        {
            if (File.Exists(psi.FileName)) psi.WorkingDirectory = Path.GetDirectoryName(psi.FileName);
        }
        catch { }
        using var p = Process.Start(psi);
        try { return p?.Id ?? 0; } catch { return 0; }
    }

    static void RunCommand(string command, bool hidden)
    {
        // With /s, cmd takes off exactly the outer quotes added here. Without it, a command with two quoted parts
        // ("C:\My App\app.exe" "my file.txt") loses its first and last quote and fails.
        var psi = new ProcessStartInfo("cmd.exe", "/s /c \"" + command + "\"")
        {
            UseShellExecute = false,
            CreateNoWindow = hidden,
            WindowStyle = hidden ? ProcessWindowStyle.Hidden : ProcessWindowStyle.Normal,
        };
        Process.Start(psi)?.Dispose();
    }

    static void RunSystem(string option, IActionHost host, int step)
    {
        switch (option)
        {
            case "playpause": Keyboard.Tap(0xB3); break;
            case "next": for (int i = 0; i < step; i++) Keyboard.Tap(0xB0); break;
            case "prev": for (int i = 0; i < step; i++) Keyboard.Tap(0xB1); break;
            case "stop": Keyboard.Tap(0xB2); break;
            case "volup": Volume(step, host); break;
            case "voldown": Volume(-step, host); break;
            case "mute": Keyboard.Tap(0xAD); break;
            case "lock": LockWorkStation(); break;
            case "micmute":
                bool? muted = Mic.Toggle();
                if (muted == null) host.ShowOsd(Names.Of("No microphone", "Couldn't find a microphone"));
                else host.MicStateChanged(muted.Value);
                break;
        }
    }

    static void TypeText(string text)
    {
        var inputs = new List<INPUT>();
        foreach (char ch in text)
        {
            if (ch == '\r') continue;
            if (ch == '\n') { inputs.Add(Keyboard.Key(0x0D, false)); inputs.Add(Keyboard.Key(0x0D, true)); continue; }
            inputs.Add(Keyboard.Unicode(ch, false));
            inputs.Add(Keyboard.Unicode(ch, true));
        }
        Keyboard.Send(inputs);
    }

    /// <summary>
    /// Windows' volume keys move the volume 2% at a time and show Windows' own volume pop-up, so even amounts are
    /// sent as key presses. Odd amounts are set directly on the speakers, with DeckPad's pop-up instead.
    /// </summary>
    static void Volume(int percent, IActionHost host)
    {
        if (percent % 2 == 0)
        {
            for (int i = 0; i < Math.Abs(percent) / 2; i++) Keyboard.Tap(percent > 0 ? (ushort)0xAF : (ushort)0xAE);
            return;
        }
        int? now = Speakers.ChangeVolume(percent);
        host.ShowOsd(now == null ? Names.Of("Volume unavailable", "Couldn't change the volume") : $"Volume {now}%");
    }

    static void Scroll(string direction, int notches)
    {
        bool sideways = direction == "left" || direction == "right";
        int amount = (direction == "up" || direction == "right" ? 120 : -120) * notches;
        var input = new INPUT
        {
            type = INPUT_MOUSE,
            u = new InputUnion { mi = new MOUSEINPUT { mouseData = unchecked((uint)amount), dwFlags = sideways ? MOUSEEVENTF_HWHEEL : MOUSEEVENTF_WHEEL } },
        };
        Keyboard.Send(new List<INPUT> { input });
    }

    // ---- Describing ------------------------------------------------------------

    /// <summary>A few words for the picture of the deck.</summary>
    public static string Describe(ActionSpec a)
    {
        if (a == null) return Names.Of("None", "Nothing");
        string t = (a.Target ?? "").Trim();
        switch (a.Type)
        {
            case "app": return t.Length == 0 ? "Open…" : ShortName(t);
            case "folder": return t.Length == 0 ? "Open folder…" : FolderName(t);
            case "website": return t.Length == 0 ? "Website…" : SiteName(t);
            case "hotkey": return t.Length == 0 ? Names.Of("Hotkey…", "Shortcut…") : Hotkey.Friendly(t);
            case "text": return "Type text";
            case "system": return OptionName(SystemOptions, t);
            case "page": return t == "next" ? "Next page" : t == "prev" ? "Previous page" : "Page " + t;
            case "scroll": return OptionName(ScrollOptions, t);
            case "brightness": return t switch { "toggle" => "Toggle", "onoff" => "Screen on/off", "down" => Names.Of("Brightness down", "Dimmer"), _ => Names.Of("Brightness up", "Brighter") };
            case "command": return "Command";
            default: return Names.Of("None", "Nothing");
        }
    }

    public static string ShortName(string path)
    {
        try
        {
            string p = Environment.ExpandEnvironmentVariables(path);
            if (File.Exists(p))
            {
                string desc = FileVersionInfo.GetVersionInfo(p).FileDescription?.Trim();
                if (!string.IsNullOrEmpty(desc) && desc.Length <= 20) return desc;
            }
            string n = Path.GetFileNameWithoutExtension(p);
            return n.Length > 0 ? char.ToUpper(n[0]) + n.Substring(1) : path;
        }
        catch { return path; }
    }

    static string FolderName(string path)
    {
        try
        {
            string p = Environment.ExpandEnvironmentVariables(path).TrimEnd('\\', '/');
            string n = Path.GetFileName(p);
            return n.Length > 0 ? n : p;
        }
        catch { return path; }
    }

    public static string SiteName(string url)
    {
        try
        {
            var u = new Uri(Url(url.Trim()));
            string host = u.Host;
            if (host.StartsWith("www.", StringComparison.OrdinalIgnoreCase)) host = host.Substring(4);
            int dot = host.LastIndexOf('.');
            if (dot > 0) host = host.Substring(0, dot);
            return host.Length > 0 ? char.ToUpper(host[0]) + host.Substring(1) : url;
        }
        catch { return url; }
    }

    /// <summary>Suggested look for a key, used while the key's look is set to automatic.</summary>
    public static IconSpec AutoIcon(ActionSpec a, IconSpec current)
    {
        var icon = new IconSpec { Auto = true, Back = current?.Back ?? "#202020", Fore = current?.Fore ?? "#FFFFFF" };
        string t = (a?.Target ?? "").Trim();
        switch (a?.Type)
        {
            case "app":
                icon.Image = t.Length > 0 ? ProgramIcons.Save(t) : "";
                if (icon.Image.Length == 0) { icon.Symbol = "Apps"; icon.Label = t.Length > 0 ? ShortName(t) : ""; }
                break;
            case "folder": icon.Symbol = "Folder"; icon.Label = t.Length > 0 ? FolderName(t) : "Folder"; break;
            case "website": icon.Symbol = "Globe"; icon.Label = t.Length > 0 ? SiteName(t) : "Website"; break;
            case "hotkey": icon.Symbol = "Keyboard"; icon.Label = Hotkey.Friendly(t).Replace(" + ", "+"); break;
            case "text": icon.Symbol = "Text"; icon.Label = "Type"; break;
            case "system":
                (icon.Symbol, icon.Label) = t switch
                {
                    "playpause" => ("Play", "Play/Pause"),
                    "next" => ("Next", "Next"),
                    "prev" => ("Previous", "Previous"),
                    "stop" => ("Stop", "Stop"),
                    "volup" => ("Volume up", "Vol +"),
                    "voldown" => ("Volume down", "Vol −"),
                    "mute" => ("Mute", "Mute"),
                    "micmute" => ("Microphone", "Mic"),
                    "lock" => ("Lock", "Lock PC"),
                    _ => ("", ""),
                };
                break;
            case "page":
                icon.Symbol = t == "prev" ? "Back" : "Forward";
                icon.Label = t == "next" ? "Next page" : t == "prev" ? "Prev page" : "Page " + t;
                break;
            case "scroll": icon.Symbol = t switch { "up" => "Up", "down" => "Down", "left" => "Back", _ => "Forward" }; icon.Label = "Scroll"; break;
            case "brightness": icon.Symbol = "Brightness"; icon.Label = t switch { "toggle" => "Toggle", "onoff" => "On / off", "down" => "Dimmer", _ => "Brighter" }; break;
            case "command": icon.Symbol = "Command"; icon.Label = "Command"; break;
        }
        return icon;
    }
}

/// <summary>Quick knob setups.</summary>
internal static class Presets
{
    public static (string Id, string Name)[] All => new[]
    {
        ("volume", Names.Of("Volume", "Volume (turn) and mute (press)")),
        ("music", Names.Of("Music", "Music: change track (turn), play/pause (press)")),
        ("scroll", Names.Of("Scroll", "Scroll up and down")),
        ("pages", Names.Of("Pages", "Flip through pages")),
        ("brightness", Names.Of("Brightness", "Deck brightness")),
    };

    public static KnobSlot Make(string id) => id switch
    {
        "volume" => new KnobSlot { Left = ActionSpec.Of("system", "voldown"), Right = ActionSpec.Of("system", "volup"), Press = ActionSpec.Of("system", "mute") },
        "music" => new KnobSlot { Left = ActionSpec.Of("system", "prev"), Right = ActionSpec.Of("system", "next"), Press = ActionSpec.Of("system", "playpause") },
        "scroll" => new KnobSlot { Left = ActionSpec.Of("scroll", "up"), Right = ActionSpec.Of("scroll", "down"), Press = new ActionSpec() },
        "pages" => new KnobSlot { Left = ActionSpec.Of("page", "prev"), Right = ActionSpec.Of("page", "next"), Press = new ActionSpec() },
        "brightness" => new KnobSlot { Left = ActionSpec.Of("brightness", "down"), Right = ActionSpec.Of("brightness", "up"), Press = new ActionSpec() },
        _ => new KnobSlot(),
    };

    static bool Same(ActionSpec a, ActionSpec b) => a.Type == b.Type && (a.Type == "none" || a.Target == b.Target);

    /// <summary>The preset this knob matches, or null if it is a custom setup.</summary>
    public static string Match(KnobSlot k)
    {
        foreach (var (id, _) in All)
        {
            var p = Make(id);
            if (Same(k.Left, p.Left) && Same(k.Right, p.Right) && Same(k.Press, p.Press)) return id;
        }
        return null;
    }

    public static string Caption(KnobSlot k) => Match(k) switch
    {
        "volume" => "Volume",
        "music" => "Music",
        "scroll" => "Scroll",
        "pages" => "Pages",
        "brightness" => "Brightness",
        _ => "Custom",
    };
}

internal static class Keyboard
{
    static readonly HashSet<ushort> Extended = new HashSet<ushort>
    {
        0x21, 0x22, 0x23, 0x24, 0x25, 0x26, 0x27, 0x28, 0x2C, 0x2D, 0x2E, 0x5B, 0x5C, 0x5D, 0x6F, 0x90, 0xA3, 0xA5,
        0xA6, 0xA7, 0xA8, 0xA9, 0xAA, 0xAB, 0xAC, 0xAD, 0xAE, 0xAF, 0xB0, 0xB1, 0xB2, 0xB3, 0xB4, 0xB5, 0xB6, 0xB7,
    };

    public static INPUT Key(ushort vk, bool up)
    {
        uint flags = (up ? KEYEVENTF_KEYUP : 0) | (Extended.Contains(vk) ? KEYEVENTF_EXTENDEDKEY : 0);
        return new INPUT
        {
            type = INPUT_KEYBOARD,
            u = new InputUnion { ki = new KEYBDINPUT { wVk = vk, wScan = (ushort)MapVirtualKey(vk, 0), dwFlags = flags } },
        };
    }

    public static INPUT Unicode(char ch, bool up) => new INPUT
    {
        type = INPUT_KEYBOARD,
        u = new InputUnion { ki = new KEYBDINPUT { wVk = 0, wScan = ch, dwFlags = KEYEVENTF_UNICODE | (up ? KEYEVENTF_KEYUP : 0) } },
    };

    public static void Tap(ushort vk) => Send(new List<INPUT> { Key(vk, false), Key(vk, true) });

    public static void Send(List<INPUT> inputs)
    {
        if (inputs.Count == 0) return;
        SendInput((uint)inputs.Count, inputs.ToArray(), Marshal.SizeOf<INPUT>());
    }
}

/// <summary>Keyboard shortcuts, stored as text such as "Ctrl+Shift+S" (key names from the Keys list).</summary>
internal static class Hotkey
{
    public static string Make(bool ctrl, bool alt, bool shift, bool win, Keys key)
    {
        var parts = new List<string>();
        if (ctrl) parts.Add("Ctrl");
        if (alt) parts.Add("Alt");
        if (shift) parts.Add("Shift");
        if (win) parts.Add("Win");
        if (key != Keys.None) parts.Add(key.ToString());
        return string.Join("+", parts);
    }

    public static bool TryParse(string text, out List<ushort> mods, out ushort key)
    {
        mods = new List<ushort>();
        key = 0;
        foreach (var raw in (text ?? "").Split('+'))
        {
            string t = raw.Trim();
            if (t.Length == 0) continue;
            switch (t.ToLowerInvariant())
            {
                case "ctrl": case "control": mods.Add(0x11); continue;
                case "alt": mods.Add(0x12); continue;
                case "shift": mods.Add(0x10); continue;
                case "win": mods.Add(0x5B); continue;
            }
            if (!Enum.TryParse(t, true, out Keys k) || (k & Keys.KeyCode) == 0) return false;
            key = (ushort)(k & Keys.KeyCode);
        }
        return key != 0 || mods.Count > 0;
    }

    public static void Send(string text)
    {
        if (!TryParse(text, out var mods, out var key)) return;
        var inputs = new List<INPUT>();
        foreach (var m in mods) inputs.Add(Keyboard.Key(m, false));
        if (key != 0) { inputs.Add(Keyboard.Key(key, false)); inputs.Add(Keyboard.Key(key, true)); }
        for (int i = mods.Count - 1; i >= 0; i--) inputs.Add(Keyboard.Key(mods[i], true));
        Keyboard.Send(inputs);
    }

    public static string Friendly(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "";
        return string.Join(" + ", text.Split('+').Select(p => p.Trim()).Where(p => p.Length > 0).Select(KeyName));
    }

    static string KeyName(string token)
    {
        switch (token.ToLowerInvariant())
        {
            case "ctrl": case "control": return "Ctrl";
            case "alt": return "Alt";
            case "shift": return "Shift";
            case "win": return "Win";
        }
        if (!Enum.TryParse(token, true, out Keys k)) return token;
        k &= Keys.KeyCode;
        switch (k)
        {
            case Keys.Return: return "Enter";
            case Keys.Escape: return "Esc";
            case Keys.Back: return "Backspace";
            case Keys.Space: return "Space";
            case Keys.Tab: return "Tab";
            case Keys.Delete: return "Delete";
            case Keys.Insert: return "Insert";
            case Keys.Home: return "Home";
            case Keys.End: return "End";
            case Keys.PageUp: return "Page Up";
            case Keys.PageDown: return "Page Down";
            case Keys.Up: return "Up";
            case Keys.Down: return "Down";
            case Keys.Left: return "Left";
            case Keys.Right: return "Right";
            case Keys.PrintScreen: return "Print Screen";
            case Keys.CapsLock: return "Caps Lock";
        }
        if (k >= Keys.D0 && k <= Keys.D9) return ((int)(k - Keys.D0)).ToString();
        if (k >= Keys.NumPad0 && k <= Keys.NumPad9) return "Num " + (int)(k - Keys.NumPad0);
        if (k >= Keys.F1 && k <= Keys.F24) return k.ToString();
        uint ch = MapVirtualKey((uint)k, 2);
        if (ch > 32 && (ch & 0x80000000) == 0) return ((char)ch).ToString();
        return k.ToString();
    }
}

/// <summary>Microphone mute through the Windows Core Audio API.</summary>
internal static class Mic
{
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    internal class MMDeviceEnumeratorCom { }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDeviceEnumerator
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IMMDevice
    {
        [PreserveSig] int Activate(ref Guid iid, int clsCtx, IntPtr activationParams, [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IAudioEndpointVolume
    {
        [PreserveSig] int RegisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int UnregisterControlChangeNotify(IntPtr notify);
        [PreserveSig] int GetChannelCount(out uint count);
        [PreserveSig] int SetMasterVolumeLevel(float db, ref Guid context);
        [PreserveSig] int SetMasterVolumeLevelScalar(float level, ref Guid context);
        [PreserveSig] int GetMasterVolumeLevel(out float db);
        [PreserveSig] int GetMasterVolumeLevelScalar(out float level);
        [PreserveSig] int SetChannelVolumeLevel(uint channel, float db, ref Guid context);
        [PreserveSig] int SetChannelVolumeLevelScalar(uint channel, float level, ref Guid context);
        [PreserveSig] int GetChannelVolumeLevel(uint channel, out float db);
        [PreserveSig] int GetChannelVolumeLevelScalar(uint channel, out float level);
        [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid context);
        [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    internal const int eRender = 0, eCapture = 1, eConsole = 0, eCommunications = 2, CLSCTX_ALL = 23;

    /// <summary>The default device's volume control: a microphone (eCapture) unless flow says speakers (eRender).</summary>
    internal static IAudioEndpointVolume Endpoint(IMMDeviceEnumerator en, int role, int flow = eCapture)
    {
        if (en.GetDefaultAudioEndpoint(flow, role, out var dev) != 0 || dev == null) return null;
        Guid iid = typeof(IAudioEndpointVolume).GUID;
        return dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out object o) == 0 ? o as IAudioEndpointVolume : null;
    }

    public static bool? IsMuted()
    {
        try
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            var vol = Endpoint(en, eConsole);
            if (vol == null || vol.GetMute(out bool muted) != 0) return null;
            return muted;
        }
        catch (Exception ex) { Log.Write("Mic state: " + ex.Message); return null; }
    }

    /// <summary>Flips mute on the default microphone (and the default call microphone). Returns the new state.</summary>
    public static bool? Toggle()
    {
        try
        {
            var en = (IMMDeviceEnumerator)new MMDeviceEnumeratorCom();
            var main = Endpoint(en, eConsole);
            if (main == null || main.GetMute(out bool muted) != 0) return null;
            bool target = !muted;
            Guid ctx = Guid.Empty;
            int hr = main.SetMute(target, ref ctx);
            if (hr < 0) Log.Write($"Mic mute failed (0x{hr:x8})");
            var calls = Endpoint(en, eCommunications);
            if (calls != null && (hr = calls.SetMute(target, ref ctx)) < 0) Log.Write($"Call-mic mute failed (0x{hr:x8})");
            // Report what actually happened, not what was asked for.
            return main.GetMute(out bool now) == 0 ? now : (bool?)null;
        }
        catch (Exception ex) { Log.Write("Mic toggle: " + ex.Message); return null; }
    }
}

/// <summary>The default speakers' volume, for steps Windows' volume keys can't make (they move 2% at a time).</summary>
internal static class Speakers
{
    /// <summary>Moves the volume by percent and unmutes, as the volume keys do. Returns the new volume, or null.</summary>
    public static int? ChangeVolume(int percent)
    {
        try
        {
            var en = (Mic.IMMDeviceEnumerator)new Mic.MMDeviceEnumeratorCom();
            var vol = Mic.Endpoint(en, Mic.eConsole, Mic.eRender);
            if (vol == null || vol.GetMasterVolumeLevelScalar(out float now) != 0) return null;
            int target = Math.Max(0, Math.Min(100, (int)Math.Round(now * 100) + percent));
            Guid ctx = Guid.Empty;
            int hr = vol.SetMasterVolumeLevelScalar(target / 100f, ref ctx);
            if (hr < 0) { Log.Write($"Volume change failed (0x{hr:x8})"); return null; }
            vol.SetMute(false, ref ctx);
            return target;
        }
        catch (Exception ex) { Log.Write("Volume: " + ex.Message); return null; }
    }
}

/// <summary>Takes a program's own icon and keeps a copy in the icons folder.</summary>
internal static class ProgramIcons
{
    public static string Save(string path)
    {
        try
        {
            string p = Environment.ExpandEnvironmentVariables(path);
            if (!File.Exists(p)) return "";
            using var bmp = Extract(p);
            if (bmp == null) return "";
            string name = "app-" + Hash(p.ToLowerInvariant()) + ".png";
            string file = Path.Combine(Store.IconsDir, name);
            Directory.CreateDirectory(Store.IconsDir);
            if (!File.Exists(file)) bmp.Save(file, ImageFormat.Png);
            return name;
        }
        catch (Exception ex) { Log.Write("Icon from program: " + ex.Message); return ""; }
    }

    static Bitmap Extract(string path)
    {
        string ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext == ".exe" || ext == ".dll" || ext == ".ico")
        {
            if (SHDefExtractIcon(path, 0, 0, out IntPtr large, out IntPtr small, (16u << 16) | 64u) == 0 && large != IntPtr.Zero)
            {
                try { using var icon = Icon.FromHandle(large); return icon.ToBitmap(); }
                finally { DestroyIcon(large); if (small != IntPtr.Zero) DestroyIcon(small); }
            }
        }
        using var assoc = Icon.ExtractAssociatedIcon(path);
        return assoc?.ToBitmap();
    }

    static string Hash(string s)
    {
        uint h = 2166136261;
        foreach (char c in s) { h ^= c; h *= 16777619; }
        return h.ToString("x8");
    }
}
