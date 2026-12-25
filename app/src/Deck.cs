using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using Microsoft.Win32.SafeHandles;
using static DeckPad.Native;

namespace DeckPad;

/// <summary>Every physical control. Keys 1-6 have screens (row by row, top-left first).</summary>
internal enum DeckControl { Key1, Key2, Key3, Key4, Key5, Key6, ButtonLeft, ButtonMiddle, ButtonRight, KnobBig, KnobLeft, KnobRight }

internal enum DeckInput { Press, Release, TurnLeft, TurnRight }

/// <summary>
/// Decks of the Mirabox "N3" family. Same layout and protocol; the list comes from the open-source
/// opendeck-akp03 plugin. Only 5548:1001 (VSD) has been tested with this app.
/// </summary>
internal sealed class DeckModel
{
    public readonly ushort Vid, Pid;
    public readonly string Name;
    public readonly int Protocol;
    public readonly bool Tested;

    DeckModel(ushort vid, ushort pid, string name, int protocol, bool tested = false)
    {
        Vid = vid; Pid = pid; Name = name; Protocol = protocol; Tested = tested;
    }

    public int KeyPixels => Protocol >= 3 ? 64 : 60;
    public bool RotateImages => Protocol >= 3;
    public bool ReportsRelease => Protocol >= 3;

    public static readonly DeckModel[] All =
    {
        new DeckModel(0x5548, 0x1001, "VSD Stream Dock (N3)", 3, tested: true),
        new DeckModel(0x0300, 0x1001, "Ajazz AKP03", 2),
        new DeckModel(0x0300, 0x1002, "Ajazz AKP03E", 2),
        new DeckModel(0x0300, 0x1003, "Ajazz AKP03R", 2),
        new DeckModel(0x0300, 0x3002, "Ajazz AKP03E (rev. 2)", 3),
        new DeckModel(0x0300, 0x3003, "Ajazz AKP03R (rev. 2)", 3),
        new DeckModel(0x6602, 0x1000, "Mirabox N3", 2),
        new DeckModel(0x6602, 0x1002, "Mirabox N3", 2),
        new DeckModel(0x6603, 0x1002, "Mirabox N3", 3),
        new DeckModel(0x6603, 0x1003, "Mirabox N3", 3),
        new DeckModel(0x1500, 0x3001, "Soomfon Stream Controller SE", 3),
        new DeckModel(0x0B00, 0x1001, "Mars Gaming MSD-TWO", 2),
        new DeckModel(0x0200, 0x2000, "Redragon SS-551", 3),
    };

    public static DeckModel Find(ushort vid, ushort pid) => All.FirstOrDefault(m => m.Vid == vid && m.Pid == pid);
}

internal sealed class HidInfo
{
    public string Path, Serial;
    public ushort Vid, Pid, UsagePage, Usage;
    public int InLen, OutLen;
}

internal static class Hid
{
    static readonly Regex Ids = new Regex(@"vid_([0-9a-f]{4})&pid_([0-9a-f]{4})", RegexOptions.IgnoreCase);

    public static bool TryParseIds(string path, out ushort vid, out ushort pid)
    {
        vid = pid = 0;
        var m = Ids.Match(path ?? "");
        if (!m.Success) return false;
        vid = Convert.ToUInt16(m.Groups[1].Value, 16);
        pid = Convert.ToUInt16(m.Groups[2].Value, 16);
        return true;
    }

    /// <summary>Device paths of every HID interface currently plugged in.</summary>
    public static List<string> Paths()
    {
        var result = new List<string>();
        HidD_GetHidGuid(out var guid);
        IntPtr set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DIGCF_PRESENT | DIGCF_DEVICEINTERFACE);
        if (set == new IntPtr(-1)) return result;
        try
        {
            var data = new SP_DEVICE_INTERFACE_DATA { cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>() };
            for (int i = 0; SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, i, ref data); i++)
            {
                SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out int size, IntPtr.Zero);
                if (size <= 0) continue;
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    Marshal.WriteInt32(buf, IntPtr.Size == 8 ? 8 : 6);
                    if (SetupDiGetDeviceInterfaceDetail(set, ref data, buf, size, out _, IntPtr.Zero))
                        result.Add(Marshal.PtrToStringUni(buf + 4));
                }
                finally { Marshal.FreeHGlobal(buf); }
            }
        }
        finally { SetupDiDestroyDeviceInfoList(set); }
        return result;
    }

    /// <summary>Reads IDs, usage page and report sizes without taking the device.</summary>
    public static HidInfo Query(string path)
    {
        using var h = CreateFile(path, 0, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
        if (h.IsInvalid) return null;
        var attr = new HIDD_ATTRIBUTES { Size = Marshal.SizeOf<HIDD_ATTRIBUTES>() };
        if (!HidD_GetAttributes(h, ref attr)) return null;
        if (!HidD_GetPreparsedData(h, out IntPtr pp)) return null;
        try
        {
            if (HidP_GetCaps(pp, out var caps) != HIDP_STATUS_SUCCESS) return null;
            string serial = "";
            var sb = new byte[256];
            if (HidD_GetSerialNumberString(h, sb, sb.Length)) serial = Encoding.Unicode.GetString(sb).TrimEnd('\0');
            return new HidInfo
            {
                Path = path, Serial = serial, Vid = attr.VendorID, Pid = attr.ProductID,
                UsagePage = caps.UsagePage, Usage = caps.Usage,
                InLen = caps.InputReportByteLength, OutLen = caps.OutputReportByteLength,
            };
        }
        finally { HidD_FreePreparsedData(pp); }
    }
}

/// <summary>
/// Talks to the deck. Protocol from the open-source mirajazz / opendeck-akp03 projects.
/// Only these commands are sent: DIS (wake), LIG (brightness), CLE (clear), BAT (key image),
/// STP (show images), CONNECT (keep-alive), HAN (sleep on exit). Nothing writes the boot logo.
/// </summary>
internal sealed class Deck
{
    public const ushort ControlUsagePage = 0xFFA0;

    readonly object sync = new object();
    SafeFileHandle writeHandle, readHandle;
    int outLen, generation, oddPackets;

    public DeckModel Model { get; private set; }
    public string Serial { get; private set; } = "";
    public bool Connected { get { lock (sync) return writeHandle != null; } }

    /// <summary>Raised on a background thread.</summary>
    public event Action<DeckControl, DeckInput> Input;
    /// <summary>Raised on any thread.</summary>
    public event Action ConnectionChanged;

    public bool TryConnect()
    {
        if (Connected) return true;
        foreach (var path in Hid.Paths())
        {
            if (!Hid.TryParseIds(path, out var vid, out var pid)) continue;
            var model = DeckModel.Find(vid, pid);
            if (model == null) continue;
            var info = Hid.Query(path);
            if (info == null || info.UsagePage != ControlUsagePage || info.OutLen < 64 || info.InLen < 16) continue;

            var w = CreateFile(path, GENERIC_WRITE, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            int werr = Marshal.GetLastWin32Error();
            var r = CreateFile(path, GENERIC_READ, FILE_SHARE_READ | FILE_SHARE_WRITE, IntPtr.Zero, OPEN_EXISTING, 0, IntPtr.Zero);
            int rerr = Marshal.GetLastWin32Error();
            if (w.IsInvalid || r.IsInvalid)
            {
                w.Dispose(); r.Dispose();
                Log.Write($"Could not open {path} (errors {werr}/{rerr})");
                continue;
            }

            int gen;
            lock (sync)
            {
                writeHandle = w; readHandle = r; outLen = info.OutLen;
                Model = model; Serial = info.Serial ?? "";
                gen = ++generation;
            }
            int inLen = info.InLen;
            new Thread(() => ReadLoop(r, inLen, gen)) { IsBackground = true, Name = "Deck reader" }.Start();
            Log.Write($"Connected: {model.Name} {vid:x4}:{pid:x4}, serial {Serial}, reports in {info.InLen} / out {info.OutLen}");
            ConnectionChanged?.Invoke();
            return true;
        }
        return false;
    }

    void ReadLoop(SafeFileHandle h, int len, int gen)
    {
        var buf = new byte[len];
        string why;
        try
        {
            while (true)
            {
                bool ok = ReadFile(h, buf, len, out int n, IntPtr.Zero);
                if (!ok || n <= 0) { why = "read stopped (error " + Marshal.GetLastWin32Error() + ")"; break; }
                if (gen != Volatile.Read(ref generation)) return;
                try { Decode(buf, n); }
                catch (Exception ex) { Log.Write("Input error: " + ex.Message); }
            }
        }
        catch (Exception ex) { why = "read stopped (" + ex.GetType().Name + ")"; }   // handle closed by Lost() on another thread
        Lost(gen, why);
    }

    void Decode(byte[] b, int n)
    {
        int k = -1;
        for (int i = 0; i <= 3 && i + 2 < n; i++)
            if (b[i] == (byte)'A' && b[i + 1] == (byte)'C' && b[i + 2] == (byte)'K') { k = i; break; }
        if (k < 0 || k + 10 >= n)
        {
            if (oddPackets++ < 20) Log.Write("Unrecognised deck packet: " + BitConverter.ToString(b, 0, Math.Min(n, 16)));
            return;
        }

        byte code = b[k + 9], state = b[k + 10];
        DeckInput press = Model.ReportsRelease && state == 0 ? DeckInput.Release : DeckInput.Press;
        DeckControl c;
        DeckInput what = press;
        switch (code)
        {
            case >= 1 and <= 6: c = DeckControl.Key1 + (code - 1); break;
            case 0x25: c = DeckControl.ButtonLeft; break;
            case 0x30: c = DeckControl.ButtonMiddle; break;
            case 0x31: c = DeckControl.ButtonRight; break;
            case 0x35: c = DeckControl.KnobBig; break;
            case 0x33: c = DeckControl.KnobLeft; break;
            case 0x34: c = DeckControl.KnobRight; break;
            case 0x50: c = DeckControl.KnobBig; what = DeckInput.TurnLeft; break;
            case 0x51: c = DeckControl.KnobBig; what = DeckInput.TurnRight; break;
            case 0x90: c = DeckControl.KnobLeft; what = DeckInput.TurnLeft; break;
            case 0x91: c = DeckControl.KnobLeft; what = DeckInput.TurnRight; break;
            case 0x60: c = DeckControl.KnobRight; what = DeckInput.TurnLeft; break;
            case 0x61: c = DeckControl.KnobRight; what = DeckInput.TurnRight; break;
            default:
                if (oddPackets++ < 20) Log.Write($"Unknown deck input code 0x{code:x2} state {state}");
                return;
        }
        Input?.Invoke(c, what);
    }

    void Lost(int gen, string why)
    {
        SafeFileHandle w, r;
        lock (sync)
        {
            if (gen != generation || writeHandle == null) return;
            w = writeHandle; r = readHandle;
            writeHandle = readHandle = null;
            generation++;
        }
        try { CancelIoEx(r, IntPtr.Zero); } catch { }
        w.Dispose();
        r.Dispose();
        Log.Write("Deck disconnected: " + why);
        ConnectionChanged?.Invoke();
    }

    bool Send(byte[] payload)
    {
        int gen, err;
        lock (sync)
        {
            if (writeHandle == null) return false;
            var report = new byte[outLen];   // byte 0 = report ID 0
            Buffer.BlockCopy(payload, 0, report, 1, Math.Min(payload.Length, outLen - 1));
            if (WriteFile(writeHandle, report, outLen, out _, IntPtr.Zero)) return true;
            err = Marshal.GetLastWin32Error();
            gen = generation;
        }
        Lost(gen, "write failed (error " + err + ")");
        return false;
    }

    static byte[] Crt(string command, params byte[] extra)
    {
        var head = Encoding.ASCII.GetBytes("CRT\0\0" + command);
        var all = new byte[head.Length + extra.Length];
        Buffer.BlockCopy(head, 0, all, 0, head.Length);
        Buffer.BlockCopy(extra, 0, all, head.Length, extra.Length);
        return all;
    }

    public bool Wake() => Send(Crt("DIS"));
    /// <summary>percent is how bright it should look (the slider); BrightnessCurve turns it into the deck's own level.</summary>
    public bool SetBrightness(int percent) => Send(Crt("LIG", 0, 0, (byte)BrightnessCurve.ToDeck(percent)));
    public bool Refresh() => Send(Crt("STP"));
    public bool KeepAlive() => Send(Crt("CONNECT"));
    public bool ClearAll() => Send(Crt("CLE", 0, 0, 0, 0xFF)) && Refresh();

    /// <summary>Upload one key image (key 1-6, from EncodeKey). Call Refresh() afterwards to show it.</summary>
    public bool SetKeyImage(int key, byte[] jpeg)
    {
        if (!Connected) return false;
        if (!Send(Crt("BAT", 0, 0, (byte)(jpeg.Length >> 8), (byte)jpeg.Length, (byte)key))) return false;
        int chunk = outLen - 1;
        for (int i = 0; i < jpeg.Length; i += chunk)
        {
            var part = new byte[Math.Min(chunk, jpeg.Length - i)];
            Buffer.BlockCopy(jpeg, i, part, 0, part.Length);
            if (!Send(part)) return false;
        }
        return true;
    }

    /// <summary>Blank the keys and put the screen to sleep (used when the app quits).</summary>
    public void Shutdown()
    {
        if (!Connected) return;
        Send(Crt("CLE", 0, 0, 0x44, 0x43));
        Send(Crt("HAN"));
        int gen;
        lock (sync) gen = generation;
        Lost(gen, "app closed");
    }

    /// <summary>A key picture as this deck wants it.</summary>
    public byte[] EncodeKey(Bitmap art)
    {
        int px = Model?.KeyPixels ?? 64;
        using var bmp = new Bitmap(px, px, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.PixelOffsetMode = PixelOffsetMode.HighQuality;
            g.DrawImage(art, 0, 0, px, px);
        }
        if (Model?.RotateImages ?? true) bmp.RotateFlip(RotateFlipType.Rotate90FlipNone);   // 90 degrees clockwise
        var codec = ImageCodecInfo.GetImageEncoders().First(e => e.FormatID == ImageFormat.Jpeg.Guid);
        using var ps = new EncoderParameters(1);
        ps.Param[0] = new EncoderParameter(System.Drawing.Imaging.Encoder.Quality, 92L);
        using var ms = new MemoryStream();
        bmp.Save(ms, codec, ps);
        return ms.ToArray();
    }

    /// <summary>For the Help screen: vendor-specific HID interfaces that are plugged in.</summary>
    public static string Diagnostics()
    {
        var sb = new StringBuilder();
        foreach (var p in Hid.Paths())
        {
            var i = Hid.Query(p);
            if (i == null || i.UsagePage < 0xFF00) continue;
            var m = DeckModel.Find(i.Vid, i.Pid);
            sb.AppendLine($"  {i.Vid:x4}:{i.Pid:x4} usage page {i.UsagePage:x4} in {i.InLen} out {i.OutLen}{(m != null ? "  <- " + m.Name : "")}");
        }
        return sb.Length > 0 ? sb.ToString() : "  (none)\r\n";
    }
}

/// <summary>
/// Turns the brightness slider (0-100) into what the deck gets: its own light level (LIG, whole numbers 0-100) and how
/// much light the key pictures give off (they are drawn darker).
/// The deck's level 1 is its dimmest and is still too bright for a dark room, and its levels 1 to 11 look the same
/// (the General, 2026-12-07: "I see no diffenence in brightness between 10% and 40%", which were levels 1 and 11).
/// Its levels 62 to 100 look the same too (the General, 2026-12-10: "brightness level 70-100 look the same", which were
/// levels 62, 75, 87 and 100). So:
///   0       off: level 0 and black pictures.
///   1-29    level 1, pictures from very dark up to full, in even-looking steps (CIE lightness 10 to 100).
///   30-100  full pictures, level 11 up to 62 in equal steps.
/// </summary>
internal static class BrightnessCurve
{
    const int PictureTop = 30;   // the first slider step with full pictures
    const int BaseLevel = 11;    // the deck's level at that step; levels below it look like level 1
    const int TopLevel = 62;     // the deck's level at slider 100; levels above it look like level 62
    const double DarkestLightness = 10;   // CIE lightness of the pictures at slider 1 (100 = full): about 1% of the light

    public static int ToDeck(int percent)
    {
        if (percent <= 0) return 0;
        if (percent < PictureTop) return 1;
        double t = (Math.Min(100, percent) - PictureTop) / (double)(100 - PictureTop);
        return (int)Math.Round(BaseLevel + t * (TopLevel - BaseLevel), MidpointRounding.AwayFromZero);
    }

    /// <summary>How much of their light the key pictures keep: 0 when off, below 1 at slider 1-29, else 1.</summary>
    public static double Picture(int percent)
    {
        if (percent <= 0) return 0;
        if (percent >= PictureTop) return 1;
        double l = DarkestLightness + (100 - DarkestLightness) * (percent - 1) / (PictureTop - 1);
        return Lighting(l);
    }

    /// <summary>CIE lightness (0-100, how bright it looks) to light (0-1).</summary>
    static double Lighting(double l) => l > 8 ? Math.Pow((l + 16) / 116.0, 3) : l / 903.3;

    /// <summary>For settings saved as the deck's own level (setup version 1): the slider step with that level.</summary>
    public static int FromDeck(int level)
    {
        if (level <= 0) return 0;
        if (level <= BaseLevel) return PictureTop;
        double t = (Math.Min(TopLevel, level) - BaseLevel) / (double)(TopLevel - BaseLevel);
        return (int)Math.Round(PictureTop + t * (100 - PictureTop), MidpointRounding.AwayFromZero);
    }

    /// <summary>
    /// For settings saved before 2026-12-10 (setup version 3, when slider 30-100 ran up to level 100): the slider step
    /// with the same deck level. Below slider 30 nothing changed.
    /// </summary>
    public static int FromVersion3(int old)
    {
        if (old < PictureTop) return old;
        double t = (Math.Min(100, old) - PictureTop) / (double)(100 - PictureTop);
        return FromDeck((int)Math.Round(BaseLevel + t * (100 - BaseLevel), MidpointRounding.AwayFromZero));
    }

    /// <summary>For settings saved with the 2026-12-06 curve (setup version 2): the slider step that looks the same.</summary>
    public static int FromVersion2(int old)
    {
        if (old <= 0) return 0;
        double light = 100 * Lighting(Math.Min(100, old));   // that curve's light, in deck levels
        if (light >= 1) return FromDeck((int)Math.Round(light, MidpointRounding.AwayFromZero));
        int best = 1;   // below level 1 it darkened the pictures: pick the step whose pictures are closest
        for (int s = 2; s < PictureTop; s++)
            if (Math.Abs(Picture(s) - light) < Math.Abs(Picture(best) - light)) best = s;
        return best;
    }
}
