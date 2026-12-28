using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("DeckPad")]
[assembly: AssemblyDescription("Set up what each key, button and knob on your stream deck does.")]
[assembly: AssemblyProduct("DeckPad")]
[assembly: AssemblyCopyright("Made for friends and family")]
[assembly: AssemblyVersion("1.3.0.0")]
[assembly: AssemblyFileVersion("1.3.0.0")]

namespace DeckPad;

internal static class Program
{
    public const string Version = "1.3";

    static bool Has(string[] args, string flag) => args.Any(a => a.Equals(flag, StringComparison.OrdinalIgnoreCase));

    [STAThread]
    static void Main(string[] args)
    {
        var mutex = new Mutex(true, @"Local\DeckPad.Instance.6f1e2c", out bool first);
        var showRequest = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\DeckPad.Show.6f1e2c");
        var quitRequest = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\DeckPad.Quit.6f1e2c");

        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);

        if (Has(args, "--uninstall"))
        {
            RunUninstall(mutex, first, quitRequest);
            return;
        }
        if (!first)
        {
            // Already running. A different DeckPad.exe is an update: close the running copy and carry on below, which
            // installs this one. Otherwise ask the running copy to open its window.
            bool update = !Install.IsInstalledCopy && !Has(args, "--no-install") && Install.IsUpdate();
            if (!update || !CloseRunning(mutex, quitRequest))
            {
                showRequest.Set();
                return;
            }
        }

        // First double-click from a USB stick or Downloads: install for this user and run the installed copy.
        // --no-install keeps a copy running from where it is (used while developing).
        if (!Install.IsInstalledCopy && !Has(args, "--no-install") && Install.CopyIn())
        {
            mutex.ReleaseMutex();
            mutex.Dispose();
            Install.StartInstalled(args);
            return;
        }

        Application.ThreadException += (_, e) => Crash(e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Crash(e.ExceptionObject as Exception);
        Log.Write($"DeckPad {Version} starting from {Application.ExecutablePath} (Windows {Environment.OSVersion.Version}, {(Environment.Is64BitProcess ? "64" : "32")}-bit)");
        Install.Register();
        Application.AddMessageFilter(new WheelGuard());   // scrolling must never change a setting

        var app = running = new TrayApp(Has(args, "--tray"));
        if (Has(args, "--updated")) app.ShowUpdated();
        new Thread(() =>
        {
            var handles = new WaitHandle[] { showRequest, quitRequest };
            while (true)
            {
                if (WaitHandle.WaitAny(handles) == 0) app.Post(app.ShowSettings);
                else app.Post(app.Quit);
            }
        }) { IsBackground = true, Name = "Show requests" }.Start();
        Application.Run(app);
        GC.KeepAlive(mutex);
    }

    /// <summary>Asks the running copy to quit and waits for it. True once it has.</summary>
    static bool CloseRunning(Mutex mutex, EventWaitHandle quitRequest)
    {
        quitRequest.Set();
        try { return mutex.WaitOne(10000); }
        catch (AbandonedMutexException) { return true; }   // it ended without letting go of the mutex: ours now
    }

    static void RunUninstall(Mutex mutex, bool first, EventWaitHandle quitRequest)
    {
        if (MessageBox.Show("Remove DeckPad from this computer?\n\nThe deck stops working until DeckPad is installed again.",
                "Remove DeckPad", MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes) return;
        bool deleteSettings = MessageBox.Show("Also delete your button setup?\n\nChoose No to keep it in case you install DeckPad again.",
                "Remove DeckPad", MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) == DialogResult.Yes;
        if (!first)
        {
            CloseRunning(mutex, quitRequest);   // first, so the deck is blanked and the files are free
        }
        Install.Uninstall(deleteSettings);
        MessageBox.Show("DeckPad has been removed.", "Remove DeckPad", MessageBoxButtons.OK, MessageBoxIcon.Information);
        Install.DeleteFolderAfterExit();
    }

    static TrayApp running;
    static int crashShown;

    static void Crash(Exception ex)
    {
        Log.Write("Unexpected error: " + ex);
        if (Interlocked.Exchange(ref crashShown, 1) == 1) return;   // one window at a time, even if it keeps going wrong
        try
        {
            string report = Report.Build(running, ex);   // on this thread: it may hold the deck's lock
            void Show()
            {
                try { using var f = new ReportForm(report, ex?.Message); f.ShowDialog(); }
                catch (Exception again)
                {
                    Log.Write("Error window: " + again.Message);
                    MessageBox.Show("Something went wrong in DeckPad:\n\n" + ex?.Message + "\n\nDetails were saved to " + Log.FilePath,
                        "DeckPad", MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA) Show();
            else
            {
                var t = new Thread(Show);   // the clipboard only works from this kind of thread
                t.SetApartmentState(ApartmentState.STA);
                t.Start();
                t.Join();
            }
        }
        catch { }
        finally { crashShown = 0; }
    }
}

internal static class Log
{
    static readonly object Gate = new object();
    public static string FilePath => Path.Combine(Store.Dir, "log.txt");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(Store.Dir);
                var fi = new FileInfo(FilePath);
                if (fi.Exists && fi.Length > 512 * 1024) fi.Delete();
                File.AppendAllText(FilePath, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss}  {message}{Environment.NewLine}");
            }
        }
        catch { }
    }
}
