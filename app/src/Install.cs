using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;

namespace DeckPad;

/// <summary>
/// Per-user install, no admin: the first double-click (from a USB stick or Downloads) copies DeckPad into
/// %LOCALAPPDATA%\Programs\DeckPad, adds a Start menu entry and an entry in Settings > Apps, then runs that copy.
/// Running a newer DeckPad.exe the same way updates the installed copy. Nothing outside the user's profile is touched.
/// </summary>
internal static class Install
{
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs", "DeckPad");
    public static string ExePath => Path.Combine(Dir, "DeckPad.exe");
    static string ShortcutPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Programs), "DeckPad.lnk");
    const string UninstallKey = @"Software\Microsoft\Windows\CurrentVersion\Uninstall\DeckPad";

    static string Here => Path.GetFullPath(Application.ExecutablePath);

    public static bool IsInstalledCopy => string.Equals(Here, Path.GetFullPath(ExePath), StringComparison.OrdinalIgnoreCase);

    /// <summary>Copies this exe (and any setup file beside it) into place. False if that failed; DeckPad then runs from where it is.</summary>
    public static bool CopyIn()
    {
        try
        {
            Directory.CreateDirectory(Dir);
            CopyExe();
            foreach (var f in Directory.GetFiles(Path.GetDirectoryName(Here), "*.deckpad"))
                File.Copy(f, Path.Combine(Dir, Path.GetFileName(f)), true);
            Log.Write("Installed to " + Dir);
            return true;
        }
        catch (Exception ex)
        {
            Log.Write("Install failed, running from " + Here + " instead: " + ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Writes the file anew, as an installer does. File.Copy would also copy the "downloaded from the internet" mark,
    /// and Windows could then ask again at sign-in or from the Start menu, although the user already chose to run it.
    /// A copy that was just closed can hold its file for a moment longer, so this keeps trying for 5 seconds.
    /// </summary>
    static void CopyExe()
    {
        for (int tries = 0; ; tries++)
        {
            try { File.WriteAllBytes(ExePath, File.ReadAllBytes(Here)); return; }
            catch (Exception ex) when (tries < 25 && ex is IOException or UnauthorizedAccessException) { Thread.Sleep(200); }
        }
    }

    /// <summary>Whether this exe should replace the installed one: it is not the same file and not an older version.</summary>
    public static bool IsUpdate()
    {
        try
        {
            if (!File.Exists(ExePath)) return true;
            if (VersionOf(Here) < VersionOf(ExePath)) return false;
            return !File.ReadAllBytes(Here).SequenceEqual(File.ReadAllBytes(ExePath));
        }
        catch (Exception ex) { Log.Write("Update check: " + ex.Message); return false; }
    }

    static Version VersionOf(string exe)
    {
        var v = FileVersionInfo.GetVersionInfo(exe);
        return new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart);
    }

    public static void StartInstalled(string[] args)
    {
        var psi = new ProcessStartInfo(ExePath) { UseShellExecute = false, WorkingDirectory = Dir };
        if (args.Length > 0) psi.Arguments = string.Join(" ", args);
        Process.Start(psi)?.Dispose();
    }

    /// <summary>Start menu entry and Settings > Apps entry for the installed copy. Safe to call every start.</summary>
    public static void Register()
    {
        if (!IsInstalledCopy) return;
        try { WriteShortcut(ShortcutPath, ExePath, Dir, "Set up what each key, button and knob on your deck does."); }
        catch (Exception ex) { Log.Write("Start menu entry: " + ex.Message); }
        try
        {
            bool fresh;
            using (var existing = Registry.CurrentUser.OpenSubKey(UninstallKey)) fresh = existing == null;
            // A new install (also after an uninstall that kept the settings) starts with Windows, like the very first run.
            if (fresh) try { Startup.Set(true); } catch (Exception ex) { Log.Write("Start with Windows: " + ex.Message); }
            using var k = Registry.CurrentUser.CreateSubKey(UninstallKey);
            k.SetValue("DisplayName", "DeckPad");
            k.SetValue("DisplayVersion", Program.Version);
            k.SetValue("DisplayIcon", ExePath);
            k.SetValue("InstallLocation", Dir);
            k.SetValue("UninstallString", "\"" + ExePath + "\" --uninstall");
            k.SetValue("NoModify", 1, RegistryValueKind.DWord);
            k.SetValue("NoRepair", 1, RegistryValueKind.DWord);
            k.SetValue("EstimatedSize", (int)Math.Max(1, new FileInfo(ExePath).Length / 1024), RegistryValueKind.DWord);
        }
        catch (Exception ex) { Log.Write("Apps entry: " + ex.Message); }
    }

    /// <summary>Removes everything DeckPad added. The caller has already closed any running copy.</summary>
    public static void Uninstall(bool deleteSettings)
    {
        try { Startup.Set(false); } catch { }
        try { if (File.Exists(ShortcutPath)) File.Delete(ShortcutPath); } catch { }
        try { Registry.CurrentUser.DeleteSubKeyTree(UninstallKey, false); } catch { }
        if (deleteSettings) try { Directory.Delete(Store.Dir, true); } catch { }
    }

    /// <summary>Call last, just before exiting: the folder holds this running exe, so a hidden cmd deletes it once DeckPad has closed.</summary>
    public static void DeleteFolderAfterExit()
    {
        if (Directory.Exists(Dir))
        {
            var psi = new ProcessStartInfo("cmd.exe", $"/c ping 127.0.0.1 -n 3 > nul & rmdir /s /q \"{Dir}\"")
            {
                UseShellExecute = false, CreateNoWindow = true, WindowStyle = ProcessWindowStyle.Hidden, WorkingDirectory = Path.GetTempPath(),
            };
            try { Process.Start(psi)?.Dispose(); } catch { }
        }
    }

    // ---- .lnk files through the shell's own ShellLink object ---------------------------

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IShellLinkW
    {
        void GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder file, int max, IntPtr findData, int flags);
        void GetIDList(out IntPtr pidl);
        void SetIDList(IntPtr pidl);
        void GetDescription([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder name, int max);
        void SetDescription([MarshalAs(UnmanagedType.LPWStr)] string name);
        void GetWorkingDirectory([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder dir, int max);
        void SetWorkingDirectory([MarshalAs(UnmanagedType.LPWStr)] string dir);
        void GetArguments([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder args, int max);
        void SetArguments([MarshalAs(UnmanagedType.LPWStr)] string args);
        void GetHotkey(out short hotkey);
        void SetHotkey(short hotkey);
        void GetShowCmd(out int showCmd);
        void SetShowCmd(int showCmd);
        void GetIconLocation([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int max, out int index);
        void SetIconLocation([MarshalAs(UnmanagedType.LPWStr)] string path, int index);
        void SetRelativePath([MarshalAs(UnmanagedType.LPWStr)] string path, int reserved);
        void Resolve(IntPtr hwnd, int flags);
        void SetPath([MarshalAs(UnmanagedType.LPWStr)] string file);
    }

    /// <summary>
    /// The program a shortcut starts and the options it passes. False if it does not simply point at a program file
    /// (store apps, documents, "advertised" installer shortcuts): then the shortcut itself is what should be opened.
    /// </summary>
    public static bool ReadShortcut(string lnk, out string target, out string options)
    {
        target = options = "";
        var link = (IShellLinkW)new ShellLink();
        try
        {
            ((IPersistFile)link).Load(lnk, 0);
            var path = new StringBuilder(1024);
            var args = new StringBuilder(4096);
            link.GetPath(path, path.Capacity, IntPtr.Zero, 0);
            link.GetArguments(args, args.Capacity);
            target = path.ToString();
            options = args.ToString();
            string installer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "Installer") + "\\";
            return target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) && File.Exists(target)
                   && !target.StartsWith(installer, StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception ex) { Log.Write("Shortcut " + Path.GetFileName(lnk) + ": " + ex.Message); return false; }
        finally { Marshal.ReleaseComObject(link); }
    }

    static void WriteShortcut(string lnk, string target, string workDir, string description)
    {
        var link = (IShellLinkW)new ShellLink();
        try
        {
            link.SetPath(target);
            link.SetWorkingDirectory(workDir);
            link.SetDescription(description);
            link.SetIconLocation(target, 0);
            Directory.CreateDirectory(Path.GetDirectoryName(lnk));
            ((IPersistFile)link).Save(lnk, true);
        }
        finally { Marshal.ReleaseComObject(link); }
    }
}
