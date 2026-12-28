using System;
using System.Collections.Generic;
using System.Drawing;
using System.Threading;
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
    // When the key pictures are sent once more (see DeckWriter.Resend), in seconds: soon after the deck was last used,
    // then now and then. So a key that went wrong is right again a moment after someone touches the deck.
    const int ResendSoon = 3, ResendLater = 300;
    int resendAt;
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
        Names.Descriptive = Cfg.DescriptiveNames;

        var open = menu.Items.Add("", null, (_, __) => ShowSettings());
        open.Font = new Font(open.Font, FontStyle.Bold);
        updateItem = new ToolStripMenuItem("", null, (_, __) => InstallUpdate()) { Visible = false };
        menu.Items.Add(updateItem);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("", null, (_, __) => Quit());
        NameMenu();
        Theme.Menu(menu);
        tray =new NotifyIcon { Icon = AppIcon, Text = "DeckPad", Visible = true, ContextMenuStrip = menu };
        tray.MouseClick += (_, e) => { if (e.Button == MouseButtons.Left) ShowSettings(); };
        tray.BalloonTipClicked += (_, __) => { if (updateTip) InstallUpdate(); };
        if (readFailed)
            tray.ShowBalloonTip(10000, Names.Of("Setup reset", "DeckPad started with a fresh setup"),
                Names.Of("Saved setup unreadable. Backup: ", "Your saved button setup could not be read. A copy of the old file was kept in ") + Store.Dir, ToolTipIcon.Warning);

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
        updateTip = false;
        tray.ShowBalloonTip(8000, Names.Of("DeckPad", "DeckPad is still running"),
            Names.Of("Running in the background", "Your deck keeps working in the background. To change your buttons again, open DeckPad from the Start menu."), ToolTipIcon.Info);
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
        Log.Write("DeckPad closed");   // a start without this before it: DeckPad was ended from outside, or crashed
    }

    // ---- Updates -----------------------------------------------------------------

    readonly ToolStripMenuItem updateItem;
    Release update;      // a newer version, once one was found
    bool updateTip;      // the notification on screen is the one about the update
    int updateAt = 60;   // when to look for one, in seconds: soon after the start, then once a day

    public string UpdateName => update?.Name;
    public bool Updating { get; private set; }

    public void SetCheckUpdates(bool on)
    {
        Cfg.CheckUpdates = on;
        saveDue = true;
    }

    /// <summary>Looks for a newer version. "done" gets null, or why it did not work; without it, a new find is announced.</summary>
    public void CheckForUpdate(Action<string> done = null)
    {
        ThreadPool.QueueUserWorkItem(_ =>
        {
            Release found = null;
            string error = null;
            try { found = Updater.Check(); }
            catch (Exception ex) { error = ex.Message; Log.Write("Update check: " + ex.Message); }
            Post(() =>
            {
                if (error != null) updateAt = Math.Min(updateAt, ticks + 3600);   // likely no internet yet
                else if (!Updating)
                {
                    bool isNew = found != null && found.Version != update?.Version;
                    update = found;
                    UpdateChanged();
                    if (isNew && done == null)
                    {
                        updateTip = true;
                        tray.ShowBalloonTip(10000, Names.Of($"DeckPad {found.Name} available", $"DeckPad {found.Name} is available"),
                            Names.Of("Click to update", "Click here to update. DeckPad restarts by itself and keeps your setup."), ToolTipIcon.Info);
                    }
                }
                done?.Invoke(error);
            });
        });
    }

    /// <summary>Downloads the new version and starts it. It closes this one, installs itself and opens again.</summary>
    public void InstallUpdate()
    {
        if (update == null || Updating) return;
        Updating = true;
        updateTip = false;
        UpdateChanged();
        var release = update;
        Log.Write("Updating to " + release.Name);
        ThreadPool.QueueUserWorkItem(_ =>
        {
            try
            {
                string exe = Updater.Download(release);
                Post(() =>
                {
                    try { Updater.Run(exe, form?.Visible == true); }
                    catch (Exception ex) { UpdateFailed(ex.Message); }
                });
                Thread.Sleep(30000);   // by then this copy has long been closed
                Post(() => UpdateFailed("The new version did not start."));
            }
            catch (Exception ex) { Post(() => UpdateFailed(ex.Message)); }
        });
    }

    void UpdateFailed(string why)
    {
        if (!Updating) return;
        Updating = false;
        UpdateChanged();
        Log.Write("Update failed: " + why);
        string text = Names.Of("Update failed:\n", "The update didn't work:\n") + why + Names.Of("\n\nOpen download page?", "\n\nOpen the download page to get it yourself?");
        var owner = form?.Visible == true ? form : null;
        if (MessageBox.Show(owner, text, "DeckPad", MessageBoxButtons.YesNo, MessageBoxIcon.Warning) != DialogResult.Yes) return;
        try { System.Diagnostics.Process.Start(Updater.Page)?.Dispose(); }
        catch (Exception ex) { Log.Write("Download page: " + ex.Message); }
    }

    void UpdateChanged()
    {
        updateItem.Text = UpdateText;
        updateItem.Visible = update != null;
        updateItem.Enabled = !Updating;
        form?.UpdateChanged();
    }

    public string UpdateText => Updating ? "Updating…" : "Update to " + UpdateName;

    /// <summary>This is the first start after an update.</summary>
    public void ShowUpdated() =>
        tray.ShowBalloonTip(5000, "DeckPad", Names.Of("Updated to ", "DeckPad was updated to version ") + Program.Version, ToolTipIcon.Info);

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

    public void SetDescriptiveNames(bool on)
    {
        Cfg.DescriptiveNames = on;
        saveDue = true;
        ApplyNames();
    }

    void ApplyNames()
    {
        if (Names.Descriptive == Cfg.DescriptiveNames) return;
        Names.Descriptive = Cfg.DescriptiveNames;
        NameMenu();
        form?.NamesChanged();
    }

    void NameMenu()
    {
        menu.Items[0].Text = Names.Of("Settings…", "Set up my deck…");
        menu.Items[3].Text = Names.Of("Quit", "Quit DeckPad");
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
        else
        {
            if (ticks % 10 == 0) writer.KeepAlive();
            if (ticks >= resendAt)
            {
                writer.Resend();
                resendAt = ticks + ResendLater;
            }
        }
        if (saveDue) SaveNow();
        if (ticks % 3 == 0) CheckMic();
        if (ticks == 5 && form == null) form = new MainForm(this);   // made ahead of time, so it opens quickly
        if (ticks == 10 && Install.IsInstalledCopy) Updater.CleanUp();
        if (ticks >= updateAt)
        {
            updateAt = ticks + 24 * 3600;
            if (Cfg.CheckUpdates) CheckForUpdate();
        }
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
        resendAt = ticks + ResendSoon;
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
        resendAt = ticks + ResendSoon;   // counts from the last touch, so it stays out of the way while the deck is in use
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
            Log.Write($"Action {a.Type} failed ({ex.GetType().Name}): '{a.Target}' {ex.Message}".Replace("\r", " ").Replace("\n", " "));   // Report cuts it after the ":"
            ShowOsd(Names.Of("Action failed: ", "Couldn't do that: ") + ex.Message);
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
        ApplyNames();
        form?.Reload();
    }

    /// <summary>The deck's part of the report.</summary>
    public string Diagnostics() =>
        $"Deck: {(Deck.Connected ? Deck.Model?.Name + " " + Deck.Model?.Vid.ToString("x4") + ":" + Deck.Model?.Pid.ToString("x4") : "not connected")}, brightness {Cfg.Brightness}%\r\n" +
        "Vendor USB devices:\r\n" + Deck.Diagnostics();

    // ---- IActionHost --------------------------------------------------------------------

    public void ChangePage(string how, int count = 1)
    {
        int n = Cfg.Pages.Count;
        if (n <= 1) { ShowOsd(Names.Of("Only one page", "There is only one page")); return; }
        int target = how switch
        {
            "next" => PageIndex + count,
            "prev" => PageIndex - count,
            _ => int.TryParse(how, out int p) ? Math.Max(1, Math.Min(n, p)) - 1 : PageIndex,
        };
        SetPage(target);
        ShowOsd(PageTitle);
    }

    public string PageTitle => Names.Of($"{CurrentPage.Name} ({PageIndex + 1}/{Cfg.Pages.Count})", $"Page {PageIndex + 1} of {Cfg.Pages.Count}: {CurrentPage.Name}");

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
        ShowOsd(Cfg.Brightness == 0 ? Names.Of("Screen off", "Deck screen off") : Names.Of("Brightness ", "Deck brightness ") + Cfg.Brightness + "%");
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
        ShowOsd(muted ? Names.Of("Mic muted", "Microphone muted") : Names.Of("Mic on", "Microphone on"));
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
