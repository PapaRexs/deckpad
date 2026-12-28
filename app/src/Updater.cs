using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;
using System.Web.Script.Serialization;

namespace DeckPad;

/// <summary>A newer DeckPad on GitHub.</summary>
internal sealed class Release
{
    public Version Version;
    public string Name, Url, Sha256;   // Name is what people see: "1.4"
    public long Size;
}

/// <summary>
/// Finds and downloads newer releases from DeckPad's own GitHub page. Installing is left to the downloaded DeckPad.exe:
/// started from outside the install folder, it closes the running copy and takes its place (see Program and Install).
/// Nothing about the user is sent. All of this is slow, so none of it belongs on the window's thread.
/// </summary>
internal static class Updater
{
    public static string Api = "https://api.github.com/repos/PapaRexs/deckpad/releases/latest";
    public static string Downloads = "https://github.com/PapaRexs/deckpad/releases/download/";
    public const string Page = "https://github.com/PapaRexs/deckpad/releases/latest";
    const int MaxInfo = 2 * 1024 * 1024, MaxExe = 50 * 1024 * 1024;

    static string Dir => Path.Combine(Install.Dir, "update");

    /// <summary>The newest release, or null when this DeckPad is just as new.</summary>
    public static Release Check()
    {
        var json = new JavaScriptSerializer { MaxJsonLength = MaxInfo }.DeserializeObject(System.Text.Encoding.UTF8.GetString(Get(Api, MaxInfo))) as Dictionary<string, object>;
        string tag = Value(json, "tag_name");
        if (!TryVersion(tag, out var version)) throw new InvalidDataException("Unknown release \"" + tag + "\"");
        if (version <= Full(Assembly.GetExecutingAssembly().GetName().Version)) return null;

        var files = json.TryGetValue("assets", out var list) ? list as object[] : null;
        var file = files?.OfType<Dictionary<string, object>>().FirstOrDefault(f => Value(f, "name") == "DeckPad.exe")
            ?? throw new InvalidDataException("Release " + tag + " has no DeckPad.exe");
        string digest = Value(file, "digest"), url = Value(file, "browser_download_url");
        if (!digest.StartsWith("sha256:", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Release " + tag + " has no fingerprint");
        if (!url.StartsWith(Downloads, StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("Release " + tag + " has an unexpected download address");
        return new Release
        {
            Version = version, Name = tag.TrimStart('v', 'V'), Url = url, Sha256 = digest.Substring(7),
            Size = long.TryParse(Value(file, "size"), out long size) ? size : 0,
        };
    }

    /// <summary>Downloads the release and returns the path of its DeckPad.exe. Throws unless it is exactly the published file.</summary>
    public static string Download(Release r)
    {
        var data = Get(r.Url, MaxExe);
        string sha;
        using (var h = SHA256.Create()) sha = BitConverter.ToString(h.ComputeHash(data)).Replace("-", "");
        if (data.Length != r.Size || !sha.Equals(r.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("The download is damaged.");

        CleanUp();
        Directory.CreateDirectory(Dir);
        string exe = Path.Combine(Dir, "DeckPad.exe");
        File.WriteAllBytes(exe, data);
        // A release with the wrong file attached would otherwise be offered again and again.
        var v = FileVersionInfo.GetVersionInfo(exe);
        if (v.ProductName != "DeckPad" || new Version(v.FileMajorPart, v.FileMinorPart, v.FileBuildPart, v.FilePrivatePart) != r.Version)
        {
            CleanUp();
            throw new InvalidDataException("The release holds a different version (" + v.FileVersion + ").");
        }
        return exe;
    }

    /// <summary>Starts the downloaded DeckPad.exe, which asks this one to quit.</summary>
    public static void Run(string exe, bool showWindow)
    {
        var psi = new ProcessStartInfo(exe, showWindow ? "--updated" : "--updated --tray") { UseShellExecute = false, WorkingDirectory = Path.GetDirectoryName(exe) };
        Process.Start(psi)?.Dispose();
    }

    /// <summary>Removes the download once it has been installed.</summary>
    public static void CleanUp()
    {
        try { if (Directory.Exists(Dir)) Directory.Delete(Dir, true); }
        catch (Exception ex) { Log.Write("Update clean-up: " + ex.Message); }
    }

    static byte[] Get(string url, int max)
    {
        ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12;   // not on by default for a program built this way
        var q = (HttpWebRequest)WebRequest.Create(url);
        q.UserAgent = "DeckPad";   // GitHub refuses requests without one
        q.Timeout = q.ReadWriteTimeout = 20000;
        using var a = (HttpWebResponse)q.GetResponse();
        if (a.ResponseUri.Scheme != new Uri(Downloads).Scheme) throw new InvalidDataException("The download was sent to an unprotected address.");
        using var s = a.GetResponseStream();
        using var all = new MemoryStream();
        var part = new byte[65536];
        for (int n; (n = s.Read(part, 0, part.Length)) > 0;)
        {
            all.Write(part, 0, n);
            if (all.Length > max) throw new InvalidDataException("The download is too large.");
        }
        return all.ToArray();
    }

    static string Value(Dictionary<string, object> d, string key) => d != null && d.TryGetValue(key, out var v) ? v?.ToString() ?? "" : "";

    static bool TryVersion(string tag, out Version v)
    {
        bool ok = Version.TryParse(tag.TrimStart('v', 'V'), out v);
        if (ok) v = Full(v);
        return ok;
    }

    /// <summary>"1.4" and "1.4.0.0" are the same release, but Version thinks the second is newer.</summary>
    static Version Full(Version v) => new Version(v.Major, v.Minor, Math.Max(0, v.Build), Math.Max(0, v.Revision));
}
