using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Forms;
using static DeckPad.Native;

namespace DeckPad;

/// <summary>
/// "Second press closes it" for "Open a program or file": remembers the window a press opened, so the next press of
/// the same input closes that window (as its X button would) instead of opening another one.
/// It is the window, never the program, that is closed: explorer.exe also runs the taskbar, and calc.exe or
/// ms-settings: only start another program and exit. A window counts only if it was not showing before the press
/// and belongs to what the press started (see Belongs), so a program that was already open, or a window opened by
/// hand meanwhile, is left alone. Remembered until DeckPad closes.
/// </summary>
internal static class OpenedWindows
{
    const int WatchMs = 20000, TickMs = 200;   // slow programs can take a while to show their window
    const int SwapMs = 1000, SwapAfterMs = 5000;   // a splash screen's main window shows up about when the splash closes

    sealed class Watch
    {
        public string Opened;              // target and options: a changed action forgets its window
        public string Exe;                 // "notepad.exe" when the target is a program file
        public int Launched;               // the process the press started, 0 if Windows did not say
        public HashSet<IntPtr> Before;     // windows showing at the press
        public HashSet<int> RunningBefore; // processes running at the press
        public readonly Dictionary<IntPtr, long> FirstSeen = new Dictionary<IntPtr, long>();
        public IntPtr Window;
        public int Pid;                    // the window's own process: a reused window handle is not it
        public long Started, Vanished = -1;   // Clock times; -1: the found window has not closed
        public bool Closing;               // closed by a press: if it is still there (save prompt cancelled), close again
        public Timer Timer;
    }

    enum Link { None, Weak, Strong }

    static readonly ConditionalWeakTable<ActionSpec, Watch> watches = new ConditionalWeakTable<ActionSpec, Watch>();
    static readonly int ownPid = Process.GetCurrentProcess().Id;
    static readonly Stopwatch clock = Stopwatch.StartNew();   // milliseconds; unlike Environment.TickCount it never wraps
    static long Now => clock.ElapsedMilliseconds;

    static string Opened(ActionSpec a) => (a.Target ?? "").Trim() + "\n" + (a.Args ?? "");

    /// <summary>
    /// Closes the window the last press of this action opened, if it is still open. True if it was open (then this
    /// press must not open another one).
    /// </summary>
    public static bool CloseIfOpen(ActionSpec a, IActionHost host)
    {
        if (!watches.TryGetValue(a, out var w)) return false;
        if (w.Opened != Opened(a)) { Forget(a); return false; }   // the action was changed since
        if (!w.Closing) Look(w);   // it may have shown up since the last look
        if (!Tracked(w))
        {
            // Nothing showed up yet while what the press started is still running: it is still opening. A second
            // copy would not help (after the watch it opens again, in case it never shows a window).
            if (w.Window == IntPtr.Zero && Now - w.Started <= WatchMs && w.Launched != 0 && Processes().ContainsKey(w.Launched))
            {
                host.ShowOsd("Still opening…");
                return true;
            }
            Forget(a);
            return false;
        }
        if (!PostMessage(w.Window, WM_SYSCOMMAND, (IntPtr)SC_CLOSE, IntPtr.Zero))
        {
            int error = Marshal.GetLastWin32Error();
            Log.Write($"Close window: error {error}");
            // Windows does not let a program close the windows of one that runs as administrator (Task Manager).
            host.ShowOsd(error == 5 ? "Can't close it: it runs as administrator" : "Couldn't close that window");
            return true;
        }
        w.Closing = true;   // kept: if it does not close, the next press tries again; once gone, the next press opens
        w.Timer.Stop();
        return true;
    }

    /// <summary>Call just before opening: starts looking for the window this press opens.</summary>
    public static void WatchFor(ActionSpec a)
    {
        Forget(a);
        string target = Environment.ExpandEnvironmentVariables((a.Target ?? "").Trim());
        string exe = null;
        try
        {
            string ext = Path.GetExtension(target);
            if (ext.Equals(".exe", StringComparison.OrdinalIgnoreCase)) exe = Path.GetFileName(target);
            else if (ext.Length == 0 && (Path.IsPathRooted(target) || !target.Contains(":")))   // "notepad", not "ms-settings:"
                exe = Path.GetFileName(target) + ".exe";
        }
        catch { }
        var w = new Watch
        {
            Opened = Opened(a), Exe = exe, Started = Now,
            Before = new HashSet<IntPtr>(TopWindows().Where(IsOpen)),
            RunningBefore = new HashSet<int>(Processes().Keys),
            Timer = new Timer { Interval = TickMs },
        };
        w.Timer.Tick += (_, __) => Look(w);
        watches.Add(a, w);
        w.Timer.Start();
    }

    /// <summary>The process the press started (0 if none), once opening returned.</summary>
    public static void Started(ActionSpec a, int pid)
    {
        if (watches.TryGetValue(a, out var w)) w.Launched = pid;
    }

    public static void Forget(ActionSpec a)
    {
        if (!watches.TryGetValue(a, out var w)) return;
        w.Timer.Stop();
        w.Timer.Dispose();
        watches.Remove(a);
    }

    /// <summary>The window this action's last press opened, while it is open (for tests).</summary>
    internal static IntPtr WindowOf(ActionSpec a) => watches.TryGetValue(a, out var w) && Tracked(w) ? w.Window : IntPtr.Zero;

    static void Look(Watch w)
    {
        long now = Now;
        if (w.Closing || now - w.Started > WatchMs) { w.Timer.Stop(); return; }
        bool tracked = Tracked(w);
        if (!tracked && w.Window != IntPtr.Zero && w.Vanished < 0) w.Vanished = now;   // it closed again: a splash screen?

        IntPtr front = GetForegroundWindow(), pick = IntPtr.Zero;
        Dictionary<int, (int Parent, string Exe)> procs = null;
        foreach (var h in TopWindows())
        {
            if (w.Before.Contains(h) || !IsAppWindow(h)) continue;
            if (!w.FirstSeen.ContainsKey(h)) w.FirstSeen[h] = now;
            if (tracked) continue;   // only noting when each new window showed up (see the swap rule below)
            procs ??= Processes();
            var link = Belongs(w, h, procs);
            if (link == Link.None) continue;
            // In place of a window that closed, only one that showed up about then, or one from the started process
            // itself: not a window of the same program opened by hand meanwhile.
            if (w.Vanished >= 0 && link != Link.Strong &&
                (w.FirstSeen[h] < w.Vanished - SwapMs || w.FirstSeen[h] > w.Vanished + SwapAfterMs)) continue;
            if (h == front) { pick = h; break; }
            if (pick == IntPtr.Zero) pick = h;   // the top one, if none of them is in front
        }
        if (tracked || pick == IntPtr.Zero) return;
        w.Window = pick;
        GetWindowThreadProcessId(pick, out w.Pid);
        w.Vanished = -1;
    }

    /// <summary>
    /// Whether a new window comes from what the press started: the started process or one it started, even after
    /// the starter exited (Strong); the same program file, as explorer.exe opens its windows in the process that runs
    /// the taskbar (Weak); or, when what was started has already exited, a store app that was not running before, as
    /// calc.exe and ms-settings: start those and exit (Weak).
    /// </summary>
    static Link Belongs(Watch w, IntPtr h, Dictionary<int, (int Parent, string Exe)> procs)
    {
        GetWindowThreadProcessId(h, out int pid);
        if (w.Launched != 0)
        {
            // Up through the parents. Programs that ran before the press cannot descend from it (a reused process id).
            int p = pid;
            for (int hops = 0; hops < 16 && p != 0; hops++)
            {
                if (p == w.Launched) return Link.Strong;
                if (w.RunningBefore.Contains(p) || !procs.TryGetValue(p, out var up)) break;
                p = up.Parent;
            }
        }
        if (w.Exe != null && procs.TryGetValue(pid, out var info) && string.Equals(info.Exe, w.Exe, StringComparison.OrdinalIgnoreCase))
            return Link.Weak;
        if ((w.Launched == 0 || !procs.ContainsKey(w.Launched)) && ClassOf(h) == "ApplicationFrameWindow")
        {
            int app = StoreAppOf(h);
            if (app != 0 && !w.RunningBefore.Contains(app)) return Link.Weak;
        }
        return Link.None;
    }

    /// <summary>The process of the store app inside a store-app frame window, or 0 while it is not inside yet.</summary>
    static int StoreAppOf(IntPtr frame)
    {
        int app = 0;
        EnumChildWindows(frame, (c, _) =>
        {
            if (ClassOf(c) != "Windows.UI.Core.CoreWindow") return true;
            GetWindowThreadProcessId(c, out app);
            return false;
        }, IntPtr.Zero);
        return app;
    }

    static string ClassOf(IntPtr h)
    {
        var name = new StringBuilder(256);
        GetClassName(h, name, name.Capacity);
        return name.ToString();
    }

    static bool Tracked(Watch w)
    {
        if (!IsOpen(w.Window)) return false;
        GetWindowThreadProcessId(w.Window, out int pid);
        return pid == w.Pid;
    }

    static List<IntPtr> TopWindows()
    {
        var list = new List<IntPtr>();
        EnumWindows((h, _) => { list.Add(h); return true; }, IntPtr.Zero);   // top to bottom
        return list;
    }

    /// <summary>Running processes: id -> (parent id, program file name).</summary>
    static Dictionary<int, (int Parent, string Exe)> Processes()
    {
        var map = new Dictionary<int, (int, string)>();
        IntPtr snap = CreateToolhelp32Snapshot(TH32CS_SNAPPROCESS, 0);
        if (snap == IntPtr.Zero || snap == new IntPtr(-1)) return map;
        try
        {
            var e = new PROCESSENTRY32 { dwSize = Marshal.SizeOf(typeof(PROCESSENTRY32)) };
            for (bool ok = Process32First(snap, ref e); ok; ok = Process32Next(snap, ref e))
                map[e.th32ProcessID] = (e.th32ParentProcessID, e.szExeFile);
        }
        finally { CloseHandle(snap); }
        return map;
    }

    static bool IsOpen(IntPtr h) => h != IntPtr.Zero && IsWindow(h) && IsWindowVisible(h) && !Cloaked(h);

    /// <summary>A program's own window, as the taskbar would show it (not a pop-up, tool window or notification).</summary>
    static bool IsAppWindow(IntPtr h)
    {
        if (!IsOpen(h) || GetWindowTextLength(h) == 0) return false;
        int ex = GetWindowLong(h, GWL_EXSTYLE);
        bool appWindow = (ex & WS_EX_APPWINDOW) != 0;
        if ((ex & WS_EX_TOOLWINDOW) != 0 || ((ex & WS_EX_NOACTIVATE) != 0 && !appWindow)) return false;
        if (GetWindow(h, GW_OWNER) != IntPtr.Zero && !appWindow) return false;
        GetWindowThreadProcessId(h, out int pid);
        return pid != ownPid;
    }

    /// <summary>Hidden by Windows without being closed (store apps that are starting, or suspended).</summary>
    static bool Cloaked(IntPtr h) => DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, sizeof(int)) == 0 && cloaked != 0;
}
