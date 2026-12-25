using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;
using Microsoft.Win32;
using WinTimer = System.Windows.Forms.Timer;

namespace DeckPad;

/// <summary>Runs in the notification area: owns the deck, the settings and the settings window.</summary>
internal sealed class TrayApp : ApplicationContext, IActionHost
{
    public static readonly Icon AppIcon = LoadIcon();

    public Config Cfg { get; private set; }
    public int PageIndex { get; private set; }
    public Page CurrentPage => Cfg.Pages[Math.Max(0, Math.Min(PageIndex, Cfg.Pages.Count - 1))];
    public int PageCount => Cfg.Pages.Count;
    public readonly Deck Deck = new Deck();
    readonly DeckWriter writer;
    public bool MicMuted { get; private set; }
    public bool Quitting { get; private set; }

    readonly Control invoker = new Control();
    readonly NotifyIcon tray;
    readonly ContextMenuStrip menu = new ContextMenuStrip();
    readonly WinTimer tick = new WinTimer { Interval = 1000 };
    readonly WinTimer refreshTimer = new WinTimer { Interval = 150 };
    readonly Osd osd = new Osd();
    MainForm form;
    int ticks;
    bool saveDue, saveFailing;
    volatile bool shutDown;

    public TrayApp(bool startHidden)
    {
        _ = invoker.Handle;   // create the window used to hop onto this thread
        writer = new DeckWriter(Deck);

        Cfg = Store.Load(out bool firstRun, out bool readFailed);
        if (!readFailed) Store.CleanIcons(Cfg);   // after a failed read, keep the old pictures in case the settings come back
        if (firstRun)
        {
            try { Startup.Set(true); } catch (Exception ex) { Log.Write("Start with Windows: " + ex.Message); }
            SaveNow();
        }
        else Startup.FixPath();
        MicMuted = Mic.IsMuted() ?? false;
        Theme.Choose(Cfg.DarkMode);

        var open = menu.Items.Add("Set up my deck…", null, (_, __) => ShowSettings());
        open.Font = new Font(open.Font, FontStyle.Bold);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Quit DeckPad", null, (_, __) => Quit());
        Theme.Menu(menu);
        tray =new NotifyIcon { Icon = AppIcon, Text = "DeckPad", Visible = true, ContextMenuStrip = menu };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowSettings(); };
        if (readFailed)
            tray.ShowBalloonTip(10000, "DeckPad started with a fresh setup",
                "Your saved button setup could not be read. A copy of the old file was kept in " + Store.Dir, ToolTipIcon.Warning);

        Deck.Input += (c, k) => Post(() => HandleInput(c, k));
        Deck.ConnectionChanged += () => Post(() => form?.UpdateStatus());
        tick.Tick += (_, __) => OnTick();
        tick.Start();
        refreshTimer.Tick += (_, __) => { refreshTimer.Stop(); RefreshKeys(); };
        SystemEvents.PowerModeChanged += OnPowerChanged;
        SystemEvents.SessionEnding += OnSessionEnding;
        SystemEvents.UserPreferenceChanged += OnPreferenceChanged;
        Application.ApplicationExit += (_, __) => Shutdown();

        TryConnect();
        if (!startHidden) ShowSettings();
    }

    static Icon LoadIcon()
    {
        try { return Icon.ExtractAssociatedIcon(Application.ExecutablePath) ?? SystemIcons.Application; }
        catch { return SystemIcons.Application; }
    }

    public void Post(Action a)
    {
        try { if (invoker.IsHandleCreated && !invoker.IsDisposed) invoker.BeginInvoke(a); }
        catch (Exception ex) { Log.Write("Post: " + ex.Message); }
    }

    // ---- Window ------------------------------------------------------------------

    public void ShowSettings()
    {
        if (form == null || form.IsDisposed) form = new MainForm(this);
        if (!form.Visible) form.Show();
        if (form.WindowState == FormWindowState.Minimized) form.WindowState = FormWindowState.Normal;
        form.Activate();
        form.BringToFront();
    }

    public void SettingsHidden()
    {
        if (Cfg.TrayHintShown) return;
        Cfg.TrayHintShown = true;
        saveDue = true;
        tray.ShowBalloonTip(8000, "DeckPad is still running",
            "Your deck keeps working in the background. To change your buttons again, open DeckPad from the Start menu.", ToolTipIcon.Info);
    }

    public void Quit()
    {
        Quitting = true;
        Shutdown();
        tray.Visible = false;
        form?.Close();
        ExitThread();
    }

    void Shutdown()
    {
        if (shutDown) return;
        shutDown = true;
        SaveNow();
        try { writer.ShutdownDeck(); } catch (Exception ex) { Log.Write("Deck shutdown: " + ex.Message); }
    }

    // Another program can still stop Windows from shutting down. DeckPad then carries on (OnTick connects the deck
    // again), so this must not count as DeckPad's own shutdown, which happens only once.
    void OnSessionEnding(object sender, SessionEndingEventArgs e)
    {
        SaveNow();
        try { writer.ShutdownDeck(); } catch (Exception ex) { Log.Write("Deck shutdown: " + ex.Message); }
    }

    // Switching Windows between light and dark arrives as a "General" change.
    void OnPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
    {
        if (e.Category == UserPreferenceCategory.General) Post(ApplyTheme);
    }

    public void SetDarkMode(string choice)
    {
        Cfg.DarkMode = choice;
        saveDue = true;
        ApplyTheme();
    }

    void ApplyTheme()
    {
        if (!Theme.Choose(Cfg.DarkMode)) return;
        Theme.Menu(menu);
        form?.ThemeChanged();
    }

    void OnPowerChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume) Post(() => { if (Deck.Connected) InitDeck(); else TryConnect(); });
    }

    // ---- Deck ----------------------------------------------------------------------

    void OnTick()
    {
        ticks++;
        if (!Deck.Connected) { if (ticks % 2 == 0) TryConnect(); }
        else if (ticks % 10 == 0) writer.KeepAlive();
        if (saveDue) SaveNow();
        if (ticks % 3 == 0) CheckMic();
        if (ticks == 5 && form == null) form = new MainForm(this);   // made ahead of time, so it opens quickly
    }

    /// <summary>Keeps a mic-mute key's look right when the mic is muted somewhere else (Windows, a call app).</summary>
    void CheckMic()
    {
        bool shown = false;
        foreach (var k in CurrentPage.Keys) if (k.Action.Type == "system" && k.Action.Target == "micmute") shown = true;
        if (!shown) return;
        bool? now = Mic.IsMuted();
        if (now == null || now.Value == MicMuted) return;
        MicMuted = now.Value;
        RefreshKeys();
        form?.KeysChanged();
    }

    void TryConnect()
    {
        try { if (Deck.TryConnect()) InitDeck(); }
        catch (Exception ex) { Log.Write("Connect: " + ex.Message); }
    }

    void InitDeck()
    {
        writer.Start(Cfg.Brightness);
        RefreshKeys();
        form?.UpdateStatus();
    }

    static readonly int OwnPid = System.Diagnostics.Process.GetCurrentProcess().Id;

    static bool OurWindowInFront()
    {
        Native.GetWindowThreadProcessId(Native.GetForegroundWindow(), out int pid);
        return pid == OwnPid;
    }

    public bool IsAlert(KeySlot slot) => MicMuted && slot.Action.Type == "system" && slot.Action.Target == "micmute";

    void RefreshKeys()
    {
        if (!Deck.Connected || Deck.Model == null) return;
        var page = CurrentPage;
        double light = BrightnessCurve.Picture(Cfg.Brightness);   // 0: the keys show nothing, only black; below 1: darker than the deck's dimmest level
        shownPicture = light;
        var six = new byte[6][];
        for (int i = 0; i < 6; i++) six[i] = KeyJpeg(page.Keys[i], light);
        writer.Show(six);
    }

    /// <summary>Finished key pictures by look, so going back to a page does not draw them again.</summary>
    readonly Dictionary<string, byte[]> jpegs = new Dictionary<string, byte[]>();

    byte[] KeyJpeg(KeySlot slot, double light)
    {
        int px = Deck.Model.KeyPixels;
        bool alert = IsAlert(slot);
        var icon = slot.Icon;
        string look = light <= 0 ? "black " + px : string.Join("\n", px, Deck.Model.RotateImages, light, alert, icon.Label, icon.Symbol, icon.Image, icon.Back, icon.Fore);
        if (jpegs.TryGetValue(look, out var jpeg)) return jpeg;
        using var art = light <= 0 ? Black(px) : IconRenderer.Render(icon, px, alert);
        using var dim = light > 0 && light < 1 ? Dim(art, light) : null;
        if (jpegs.Count >= 300) jpegs.Clear();   // about 2 KB each
        return jpegs[look] = Deck.EncodeKey(dim ?? art);
    }

    /// <summary>The key pictures' light share as last sent to the deck (see BrightnessCurve.Picture).</summary>
    double shownPicture = -1;

    static Bitmap Black(int px)
    {
        var bmp = new Bitmap(px, px, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp)) g.Clear(Color.Black);
        return bmp;
    }

    /// <summary>
    /// A darker copy of a key picture that gives off this share of its light. Screens turn pixel values into light on a
    /// curve (about the 2.2 power), so the pixels are scaled by light^(1/2.2): half the light is about 73% pixel value.
    /// </summary>
    static Bitmap Dim(Bitmap art, double light)
    {
        float k = (float)Math.Pow(light, 1 / 2.2);
        var bmp = new Bitmap(art.Width, art.Height, System.Drawing.Imaging.PixelFormat.Format24bppRgb);
        using var g = Graphics.FromImage(bmp);
        using var ia = new System.Drawing.Imaging.ImageAttributes();
        ia.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix(new[]
        {
            new float[] { k, 0, 0, 0, 0 },
            new float[] { 0, k, 0, 0, 0 },
            new float[] { 0, 0, k, 0, 0 },
            new float[] { 0, 0, 0, 1, 0 },
            new float[] { 0, 0, 0, 0, 1 },
        }));
        g.Clear(Color.Black);
        g.DrawImage(art, new Rectangle(0, 0, art.Width, art.Height), 0, 0, art.Width, art.Height, GraphicsUnit.Pixel, ia);
        return bmp;
    }

    int inputsLogged;

    void HandleInput(DeckControl c, DeckInput kind)
    {
        // The deck always does its job, also while the settings window is open. Only a DeckPad pop-up in front
        // (symbol picker, file chooser, message) blocks it, so nothing changes underneath the pop-up.
        bool popupInFront = OurWindowInFront() && !(form != null && form.Visible && Form.ActiveForm == form);
        if (inputsLogged < 200 && kind != DeckInput.Release)   // enough to diagnose, without filling the log while knobs spin
        {
            inputsLogged++;
            Log.Write($"Deck input: {c} {kind}" + (popupInFront ? " (DeckPad pop-up open: ignored)" : ""));
        }
        if (popupInFront) return;
        if (form != null && form.Visible && kind != DeckInput.Release) form.Flash(c);   // light it up in the picture

        int i = (int)c;
        ActionSpec a = null;
        if (i <= 5) { if (kind == DeckInput.Press) a = CurrentPage.Keys[i].Action; }
        else if (i <= 8) { if (kind == DeckInput.Press) a = Cfg.Buttons[i - 6]; }
        else
        {
            var knob = Cfg.Knobs[i - 9];
            a = kind switch { DeckInput.TurnLeft => knob.Left, DeckInput.TurnRight => knob.Right, DeckInput.Press => knob.Press, _ => null };
        }
        if (a == null || a.Type == "none") return;
        if (inputsLogged < 200) Log.Write($"  action: {a.Type}");
        try { Actions.Run(a, this); }
        catch (Exception ex)
        {
            Log.Write($"Action {a.Type} '{a.Target}' failed: {ex.Message}");
            ShowOsd("Couldn't do that: " + ex.Message);
        }
    }

    // ---- Settings changes ---------------------------------------------------------------

    public void ConfigChanged()
    {
        saveDue = true;
        refreshTimer.Stop();
        refreshTimer.Start();
    }

    bool SaveNow()
    {
        saveDue = false;
        try
        {
            Store.Save(Cfg);
            saveFailing = false;
            return true;
        }
        catch (Exception ex)
        {
            saveDue = true;   // try again on the next tick
            if (!saveFailing) Log.Write("Save failed: " + ex.Message);
            saveFailing = true;
            return false;
        }
    }

    public void SetPage(int index)
    {
        int n = Cfg.Pages.Count;
        PageIndex = ((index % n) + n) % n;
        RefreshKeys();
        form?.OnPageChanged();
    }

    public void SetBrightness(int value)
    {
        Cfg.Brightness = Math.Max(0, Math.Min(100, value));
        writer.SetBrightness(Cfg.Brightness);
        if (BrightnessCurve.Picture(Cfg.Brightness) != shownPicture)
        {
            // Off, or below the deck's dimmest level: the pictures change. Wait until the slider stops moving, so a drag
            // does not send six pictures for every step.
            refreshTimer.Stop();
            refreshTimer.Start();
        }
        saveDue = true;
    }

    public void ReplaceConfig(Config c)
    {
        Cfg = c;
        Cfg.Normalize();
        PageIndex = 0;
        if (SaveNow()) Store.CleanIcons(Cfg);
        writer.SetBrightness(Cfg.Brightness);
        RefreshKeys();
        ApplyTheme();
        form?.Reload();
    }

    public string Diagnostics() =>
        $"DeckPad {Program.Version}\r\nWindows {Environment.OSVersion.Version}, {(Environment.Is64BitProcess ? "64" : "32")}-bit\r\n" +
        $"Deck: {(Deck.Connected ? Deck.Model?.Name + " " + Deck.Model?.Vid.ToString("x4") + ":" + Deck.Model?.Pid.ToString("x4") + ", serial " + Deck.Serial : "not connected")}\r\n" +
        "Vendor USB devices:\r\n" + Deck.Diagnostics() + "Settings: " + Store.Dir + "\r\n";

    // ---- IActionHost --------------------------------------------------------------------

    public void ChangePage(string how, int count = 1)
    {
        int n = Cfg.Pages.Count;
        if (n <= 1) { ShowOsd("There is only one page"); return; }
        int target = how switch
        {
            "next" => PageIndex + count,
            "prev" => PageIndex - count,
            _ => int.TryParse(how, out int p) ? Math.Max(1, Math.Min(n, p)) - 1 : PageIndex,
        };
        SetPage(target);
        ShowOsd($"Page {PageIndex + 1} of {n}: {CurrentPage.Name}");
    }

    public void ChangeBrightness(int delta)
    {
        SetBrightness(Cfg.Brightness + delta);
        BrightnessShown();
    }

    public void ToggleBrightness(int first, int second)
    {
        first = Math.Max(0, Math.Min(100, first));
        second = Math.Max(0, Math.Min(100, second));
        int now = Cfg.Brightness;
        // At one level, the farther one is the other. After the slider or a knob moved it, the farther one is still the
        // one that makes a press change something. Exactly halfway: the first.
        SetBrightness(Math.Abs(now - second) > Math.Abs(now - first) ? second : first);
        BrightnessShown();
    }

    public void ToggleScreen()
    {
        if (Cfg.Brightness > 0)
        {
            Cfg.DimmedFrom = Cfg.Brightness;   // remembered in the settings, so "on" also works after a restart
            SetBrightness(0);
        }
        else
        {
            // Back on where it was. If that is not known (off from the slider, say), at the usual brightness.
            int back = Cfg.DimmedFrom > 0 ? Cfg.DimmedFrom : Config.UsualBrightness;
            Cfg.DimmedFrom = -1;
            SetBrightness(back);
        }
        BrightnessShown();
    }

    void BrightnessShown()
    {
        form?.SyncBrightness();
        ShowOsd(Cfg.Brightness == 0 ? "Deck screen off" : $"Deck brightness {Cfg.Brightness}%");
    }

    public void ShowOsd(string text)
    {
        try { osd.ShowText(text); } catch (Exception ex) { Log.Write("OSD: " + ex.Message); }
    }

    public void MicStateChanged(bool muted)
    {
        MicMuted = muted;
        RefreshKeys();
        form?.KeysChanged();
        ShowOsd(muted ? "Microphone muted" : "Microphone on");
    }
}

/// <summary>The "start with Windows" entry (per user, no admin needed).</summary>
internal static class Startup
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Name = "DeckPad";
    static string Command => "\"" + Application.ExecutablePath + "\" --tray";

    public static bool IsOn()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey);
            return k?.GetValue(Name) is string;
        }
        catch { return false; }
    }

    public static void Set(bool on)
    {
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (on) k.SetValue(Name, Command);
        else k.DeleteValue(Name, false);
    }

    /// <summary>Keeps the entry pointing at this copy if DeckPad.exe was moved.</summary>
    public static void FixPath()
    {
        try
        {
            using var k = Registry.CurrentUser.OpenSubKey(RunKey, true);
            if (k?.GetValue(Name) is string v && !string.Equals(v, Command, StringComparison.OrdinalIgnoreCase)) k.SetValue(Name, Command);
        }
        catch { }
    }
}
