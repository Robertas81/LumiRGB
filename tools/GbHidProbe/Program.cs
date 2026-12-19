using System.Runtime.InteropServices;
using System.Text;

namespace GbHidProbe;

/// <summary>
/// Raw HID probe for the Gigabyte IT5701/IT5702 USB RGB controller (VID 048D, PID 5702).
/// Protocol reverse-engineered from GCC's RgbMotherboard module and cross-checked against
/// OpenRGB's GigabyteRGBFusion2USBController + txtsamu/gbrgb. All packets are 64-byte
/// FEATURE reports starting with report id 0xCC.
///
/// Commands:
///   info                       dump the 0x60 info report (fw, strip counts, flags, calibration)
///   scan                       Gen2 ARGB strip scan (if the firmware supports it)
///   sweep [-s seconds]         light every hardware zone red one by one - map zones to lights
///   set &lt;zone|all|list&gt; &lt;color&gt; [--keep] [--no-init] [--brightness N]
///   mode &lt;zone&gt; &lt;name&gt; [--color c] [--speed 0-9] [--brightness N] [--no-init]
///   raw &lt;byte hex...&gt;          send arbitrary payload bytes after the 0xCC report id
/// </summary>
internal static class Program
{
    const byte RID = 0xCC;
    const ushort VID = 0x048D, PID = 0x5702;

    const int EFF_STATIC = 1, EFF_PULSE = 2, EFF_BLINK = 3, EFF_CYCLE = 4, EFF_RANDOM = 8;

    static readonly string[] ZoneNames =
    {
        "zone 0   LED1",
        "zone 1   LED2",
        "zone 2   LED3",
        "zone 3   LED4",
        "zone 4   LED5  (= LED_C)",
        "zone 5   HDR_D_LED1  (= ARGB_V2_1/ARGB_V2_3)",
        "zone 6   HDR_D_LED2  (= ARGB_V2_2)",
        "zone 7   HDR_D_LED3",
        "zone 8   LED9",
        "zone 9   LED10",
        "zone 10  LED11",
    };

    static int Main(string[] args)
    {
        string cmd = args.Length > 0 ? args[0].ToLowerInvariant() : "info";
        try
        {
            return cmd switch
            {
                "info" or "probe" => CmdInfo(),
                "scan"            => CmdScan(),
                "sweep"           => CmdSweep(args),
                "set"             => CmdSet(args),
                "mode"            => CmdMode(args),
                "raw"             => CmdRaw(args),
                "help" or "-h" or "--help" => Help(),
                _ => Unknown(cmd),
            };
        }
        catch (Exception ex)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            return 1;
        }
        return 0;
    }

    // ------------------------------------------------------------------ commands

    static int Help()
    {
        Console.WriteLine("""
        GbHidProbe - raw HID tester for Gigabyte IT5701/IT5702 (048D:5702)

          info                      dump controller info report
          scan                      Gen2 ARGB strip scan (LED counts per header)
          sweep [-s N]              light each zone red for N seconds (default 4), in order
          set <zone|all|0,1,...> <color> [--keep] [--no-init] [--brightness N]
          mode <zone> <name> [--color c] [--speed N] [--brightness N] [--no-init]
                                   names: static breathing flashing doubleflash cycle random
          raw <hex bytes...>        send raw payload after 0xCC

        hardware zones: 0-4 = LED1..LED5 (single), 5 = HDR_D_LED1 (ARGB header 1/3),
                        6 = HDR_D_LED2 (ARGB header 2), 7..10 = extended (IT5711-style)
        """);
        return 0;
    }

    static int Unknown(string cmd)
    {
        Console.Error.WriteLine($"unknown command '{cmd}'");
        Help();
        return 2;
    }

    static int CmdInfo()
    {
        var d = OpenDev(out byte[] info);
        DumpInfo(info);
        return 0;
    }

    static int CmdScan()
    {
        var d = OpenDev(out byte[] info);
        bool gen2 = info[2] == 0 && (info[11] & 0x01) != 0 && info[3] == 1;
        Console.WriteLine($"gen2 capable: {gen2}  (device_num=0x{info[2]:X2}, strip_detect=0x{info[3]:X2}, support_flags=0x{info[11]:X2})");
        if (!gen2)
        {
            Console.WriteLine("skipping strip scan - firmware does not report Gen2 support.");
            return 0;
        }

        int[] delta = { 4, 5, 0, 1 };
        for (int slot = 0; slot < 2; slot++)
        {
            byte scanCmd = (byte)(0x38 + delta[slot]);
            byte infoCmd = (byte)(scanCmd + 2);
            d.Send(new byte[] { scanCmd, 0, 0 });
            Thread.Sleep(700);
            d.Send(new byte[] { infoCmd, 0, 0 });
            byte[]? r = d.Recv();
            if (r == null) { Console.WriteLine($"slot {slot} (header {slot + 1}): no reply"); continue; }
            int seg = r[1];
            if (seg > 15) seg = 15;
            Console.Write($"slot {slot} (header {slot + 1}): segments={seg}:");
            for (int k = 0; k < seg; k++)
            {
                ushort cnt = (ushort)(r[2 + 2 * k] | (r[2 + 2 * k + 1] << 8));
                Console.Write($" {cnt}");
            }
            Console.WriteLine();
        }
        return 0;
    }

    static int CmdSweep(string[] args)
    {
        double seconds = 4;
        for (int i = 1; i < args.Length; i++)
            if ((args[i] is "-s" or "--seconds") && i + 1 < args.Length && double.TryParse(args[++i], out var v))
                seconds = v;

        var d = OpenDev(out _);
        Init(d);
        Console.WriteLine($"each zone lights RED for {seconds:0.#}s then goes off - watch the board and note which zone reacts.");
        Console.WriteLine();
        for (int z = 0; z <= 10; z++)
        {
            string name = z < ZoneNames.Length ? ZoneNames[z] : $"zone {z}";
            Console.WriteLine($">>> {name,-42} RED");
            Static(d, z, (255, 0, 0), 255);
            Thread.Sleep((int)(seconds * 1000));
            Static(d, z, (0, 0, 0), 255);
        }
        Console.WriteLine();
        Console.WriteLine("sweep done. Tell me which zone numbers produced visible light.");
        return 0;
    }

    static int CmdSet(string[] args)
    {
        if (args.Length < 3)
        {
            Console.Error.WriteLine("usage: set <zone|all|0,1,...> <color> [--keep] [--no-init] [--brightness N]");
            return 2;
        }
        var color = ParseColor(args[2]);
        bool keep = args.Contains("--keep");
        bool noInit = args.Contains("--no-init");
        int brightness = GetIntOpt(args, "--brightness", 255);

        var d = OpenDev(out byte[] info);
        if (!noInit) Init(d);

        int[] zones = args[1].Equals("all", StringComparison.OrdinalIgnoreCase)
            ? Enumerable.Range(0, 11).ToArray()
            : args[1].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                      .Select(z => int.Parse(z)).ToArray();

        foreach (int z in zones) Static(d, z, color, brightness);

        if (keep)
        {
            bool supported = (info[11] & 0x01) != 0;
            d.Send(new byte[] { 0x47, (byte)(supported ? 1 : 0) });
            Console.WriteLine(supported ? "keep-lighting: saved (0x47=1)" : "keep-lighting: firmware does not support it");
        }
        Console.WriteLine($"set zones [{string.Join(",", zones)}] -> {args[2]} (brightness {brightness})");
        return 0;
    }

    static int CmdMode(string[] args)
    {
        if (args.Length < 3)
        {
            Console.Error.WriteLine("usage: mode <zone> <static|breathing|flashing|doubleflash|cycle|random> [--color rrggbb] [--speed 0-9] [--brightness N] [--no-init]");
            return 2;
        }
        int zone = int.Parse(args[1]);
        string name = args[2].ToLowerInvariant();
        bool noInit = args.Contains("--no-init");
        int brightness = GetIntOpt(args, "--brightness", 255);
        int speed = GetIntOpt(args, "--speed", 4);

        (byte r, byte g, byte b) color = (255, 255, 255);
        for (int i = 3; i < args.Length - 1; i++)
            if (args[i] == "--color") { color = ParseColor(args[i + 1]); break; }

        var d = OpenDev(out _);
        if (!noInit) Init(d);
        Mode(d, zone, name, color, speed, brightness);
        Console.WriteLine($"zone {zone} -> {name} (speed {speed}, brightness {brightness})");
        return 0;
    }

    static int CmdRaw(string[] args)
    {
        var d = OpenDev(out _);
        var payload = new List<byte>();
        for (int i = 1; i < args.Length; i++) payload.Add(Convert.ToByte(args[i], 16));
        if (payload.Count == 0) { Console.Error.WriteLine("usage: raw <hex bytes...>"); return 2; }
        d.Send(payload.ToArray());
        Console.WriteLine("sent: CC " + BitConverter.ToString(payload.ToArray()).Replace("-", " "));
        return 0;
    }

    // ------------------------------------------------------------------ protocol

    static void Init(Dev d)
    {
        ReadInfo(d);
        Reset(d);
        d.Send(new byte[] { 0x31, 0 });            // EnableBeat(false)
        d.Send(new byte[] { 0x32, 0 });            // strip ctrl: no built-in effect disabled
        d.Send(new byte[] { 0x34, 0, 0, 0 });      // led count reset
    }

    static void Reset(Dev d)
    {
        for (int z = 0; z < 8; z++) d.Send(new byte[] { (byte)(0x20 + z), 0, 0 });
        d.Send(new byte[] { 0x28, 0xFF, 0 });      // apply all
    }

    static void Apply(Dev d, int zone)
    {
        if (zone < 8) d.Send(new byte[] { 0x28, (byte)(1 << zone), 0 });
        else          d.Send(new byte[] { 0x28, 0xFF, (byte)(1 << (zone - 8)) });
    }

    static void Static(Dev d, int zone, (byte r, byte g, byte b) c, int brightness)
    {
        uint color0 = (uint)((c.r << 16) | (c.g << 8) | c.b);   // 0x00RRGGBB, little-endian on the wire
        d.Send(EffectPacket(zone, EFF_STATIC, brightness, color0, 0, 0, 0, 0, 0, 0, 0, 0));
        Apply(d, zone);
    }

    static void Mode(Dev d, int zone, string name, (byte r, byte g, byte b) c, int speed, int brightness)
    {
        int s = Math.Clamp(speed, 0, 9);
        int etype;
        ushort p0 = 0, p1 = 0, p2 = 0, p3 = 0;
        byte f0 = 0, f1 = 0, f2 = 0, f3 = 0;

        switch (name)
        {
            case "static":
                etype = EFF_STATIC;
                break;
            case "breathing":
                etype = EFF_PULSE;
                p0 = (ushort)(s <= 6 ? 400 + s * 100 : 1000 + (s - 6) * 200);
                p1 = p0; p2 = 200;
                break;
            case "flashing":
            case "doubleflash":
                etype = EFF_BLINK;
                p0 = 100; p1 = 100; p2 = (ushort)(s * 200 + 700);
                if (name == "doubleflash") { f1 = 1; f2 = 2; }
                break;
            case "cycle":
                etype = EFF_CYCLE;
                p0 = (ushort)(s * 100 + 300 + (s > 8 ? 1300 * (s - 8) : 0));
                p1 = (ushort)(p0 - 200);
                f0 = 7;
                break;
            case "random":
                etype = EFF_RANDOM;
                p0 = 100;
                f0 = 1; f1 = 5;
                break;
            default:
                throw new ArgumentException($"unknown mode '{name}' (static breathing flashing doubleflash cycle random)");
        }

        uint color0 = (uint)((c.r << 16) | (c.g << 8) | c.b);
        d.Send(EffectPacket(zone, etype, brightness, color0, p0, p1, p2, p3, f0, f1, f2, f3));
        Apply(d, zone);
    }

    static byte[] EffectPacket(int zone, int mode, int brightness, uint color0,
                               ushort p0, ushort p1, ushort p2, ushort p3,
                               byte f0, byte f1, byte f2, byte f3)
    {
        var b = new byte[64];
        b[0] = RID;
        b[1] = zone < 8 ? (byte)(0x20 + zone) : (byte)(0x90 + (zone - 8));
        WriteU32(b, 2, 1u << zone);       // zone0 mask
        WriteU32(b, 6, 0);                // zone1
        b[10] = 0;                        // reserved
        b[11] = (byte)mode;               // effect_type
        b[12] = (byte)brightness;         // max_brightness
        b[13] = 0;                        // min_brightness
        WriteU32(b, 14, color0);          // color0 = 0x00RRGGBB
        WriteU32(b, 18, 0);               // color1
        WriteU16(b, 22, p0);
        WriteU16(b, 24, p1);
        WriteU16(b, 26, p2);
        WriteU16(b, 28, p3);
        b[30] = f0; b[31] = f1; b[32] = f2; b[33] = f3;
        return b;
    }

    static void WriteU32(byte[] b, int off, uint v)
    {
        b[off] = (byte)v; b[off + 1] = (byte)(v >> 8); b[off + 2] = (byte)(v >> 16); b[off + 3] = (byte)(v >> 24);
    }

    static void WriteU16(byte[] b, int off, ushort v)
    {
        b[off] = (byte)v; b[off + 1] = (byte)(v >> 8);
    }

    // ------------------------------------------------------------------ info report

    static void DumpInfo(byte[] r)
    {
        Console.WriteLine("raw report (first 64 bytes):");
        for (int row = 0; row < 4; row++)
        {
            Console.Write("  ");
            for (int col = 0; col < 16; col++) Console.Write($"{r[row * 16 + col]:X2} ");
            Console.WriteLine();
        }
        Console.WriteLine();
        Console.WriteLine($"report id     : 0x{r[0]:X2}");
        Console.WriteLine($"product       : 0x{r[1]:X2}");
        Console.WriteLine($"device num    : 0x{r[2]:X2}");
        Console.WriteLine($"strip detect  : 0x{r[3]:X2}");
        uint fw = (uint)(r[4] | (r[5] << 8) | (r[6] << 16) | (r[7] << 24));
        Console.WriteLine($"fw version    : {r[4]}.{r[5]}.{r[6]}.{r[7]}   (raw u32 0x{fw:X8})");
        Console.WriteLine($"argb01_count  : 0x{r[8]:X2}   -> strip0={LedEnumName(r[8] & 0x0F)} strip1={LedEnumName(r[8] >> 4)}");
        Console.WriteLine($"argb23_count  : 0x{r[9]:X2}   -> strip2={LedEnumName(r[9] & 0x0F)} strip3={LedEnumName(r[9] >> 4)}");
        Console.WriteLine($"argb45_count  : 0x{r[10]:X2}  -> strip4={LedEnumName(r[10] & 0x0F)} strip5={LedEnumName(r[10] >> 4)}");
        Console.WriteLine($"support flags : 0x{r[11]:X2}   (bit0 = persistent lighting 0x47, bit1 = lamp array 0x48)");
        string prod = Encoding.ASCII.GetString(r, 12, 28).TrimEnd('\0');
        Console.WriteLine($"product str   : \"{prod}\"");
        DumpCal("cal_spare0", ReadU32(r, 40));
        DumpCal("cal_strip0 ", ReadU32(r, 44));
        DumpCal("cal_strip1 ", ReadU32(r, 48));
        DumpCal("rgb_cali   ", ReadU32(r, 52));
        Console.WriteLine($"chip_id       : 0x{ReadU32(r, 56):X8}");
        DumpCal("cal_spare1 ", ReadU32(r, 60));
        Console.WriteLine();
        bool gen2 = r[2] == 0 && (r[11] & 0x01) != 0 && r[3] == 1;
        Console.WriteLine($"gen2 capable  : {gen2}");
    }

    static void DumpCal(string label, uint v)
    {
        Console.WriteLine($"{label}: 0x{v:X8} -> order {DecodeCal(v)}");
    }

    static uint ReadU32(byte[] r, int off) => (uint)(r[off] | (r[off + 1] << 8) | (r[off + 2] << 16) | (r[off + 3] << 24));

    static string LedEnumName(int n) => n switch
    {
        0 => "32-led division",
        1 => "64-led division",
        2 => "256-led division",
        3 => "512-led division",
        4 => "1024-led division",
        _ => $"unknown({n})",
    };

    /// <summary>Decodes an RGB-order calibration word: byte0=B pos, byte1=G pos, byte2=R pos, byte3 must be 0.</summary>
    static string DecodeCal(uint v)
    {
        if (v == 0) return "OFF";
        byte boB = (byte)(v & 0xFF);
        byte boG = (byte)((v >> 8) & 0xFF);
        byte boR = (byte)((v >> 16) & 0xFF);
        byte boReserved = (byte)((v >> 24) & 0xFF);
        bool ok = boReserved == 0 && boR < 3 && boG < 3 && boB < 3 && boR != boG && boR != boB && boG != boB;
        if (!ok) return "INVALID";
        char[] outBuf = new char[3];
        outBuf[boR] = 'R';
        outBuf[boG] = 'G';
        outBuf[boB] = 'B';
        return new string(outBuf);
    }

    // ------------------------------------------------------------------ device open

    static (byte r, byte g, byte b) ParseColor(string s)
    {
        s = s.Trim().TrimStart('#');
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["red"] = "ff0000", ["green"] = "00ff00", ["blue"] = "0000ff", ["white"] = "ffffff",
            ["purple"] = "ff00ff", ["yellow"] = "ffff00", ["cyan"] = "00ffff",
            ["off"] = "000000", ["black"] = "000000",
        };
        if (names.TryGetValue(s, out string? hex)) s = hex;
        if (s.Length != 6) throw new FormatException($"bad color '{s}' - use RRGGBB or a name");
        byte r = Convert.ToByte(s.Substring(0, 2), 16);
        byte g = Convert.ToByte(s.Substring(2, 2), 16);
        byte b = Convert.ToByte(s.Substring(4, 2), 16);
        return (r, g, b);
    }

    static int GetIntOpt(string[] args, string name, int def)
    {
        for (int i = 0; i < args.Length - 1; i++)
            if (args[i] == name && int.TryParse(args[i + 1], out int v)) return v;
        return def;
    }

    static Dev OpenDev(out byte[] info)
    {
        List<string> paths = EnumerateHidPaths();
        if (paths.Count == 0)
            throw new InvalidOperationException("no HID interface for VID_048D&PID_5702 found - is the board powered on?");

        foreach (string path in paths)
        {
            IntPtr h = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
            if (h == new IntPtr(-1)) continue;

            foreach (bool feature in new[] { true, false })
            {
                var d = new Dev { H = h, Path = path, Feature = feature };
                byte[]? r = ReadInfo(d);
                if (r != null && LooksValid(r))
                {
                    info = r;
                    Console.WriteLine($"device : {path}");
                    Console.WriteLine($"transport: {(feature ? "feature report (HidD_SetFeature/GetFeature)" : "output report (WriteFile/ReadFile)")}");
                    Console.WriteLine();
                    return d;
                }
            }
            CloseHandle(h);
        }
        throw new InvalidOperationException("found HID interfaces but none answered the 0x60 info command");
    }

    static bool LooksValid(byte[] r)
    {
        if (r[0] != RID) return false;
        // fw bytes non-zero, or a printable product string
        if (r[4] != 0 || r[5] != 0 || r[6] != 0 || r[7] != 0) return true;
        for (int i = 12; i < 40; i++)
            if (r[i] != 0 && (r[i] < 0x20 || r[i] > 0x7E)) return false;
        return false;
    }

    static byte[]? ReadInfo(Dev d)
    {
        if (!d.Send(new byte[] { 0x60, 0x00 })) return null;
        Thread.Sleep(10);
        return d.Recv();
    }

    static List<string> EnumerateHidPaths()
    {
        Guid hidGuid = new("4d1e55b2-f16f-11cf-88cb-001111000030");
        IntPtr set = SetupDiGetClassDevsW(ref hidGuid, null, IntPtr.Zero, 0x12); // DIGCF_PRESENT | DIGCF_DEVICEINTERFACE
        if (set == new IntPtr(-1)) throw new MarshalException("SetupDiGetClassDevsW failed: " + Marshal.GetLastWin32Error());

        var result = new List<string>();
        try
        {
            var iid = new SP_DEVICE_INTERFACE_DATA();
            iid.cbSize = Marshal.SizeOf<SP_DEVICE_INTERFACE_DATA>();

            for (uint i = 0; ; i++)
            {
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref hidGuid, i, ref iid)) break;

                SetupDiGetDeviceInterfaceDetailW(set, ref iid, IntPtr.Zero, 0, out uint req, IntPtr.Zero);
                if (req == 0) continue;

                int diSize = Marshal.SizeOf<SP_DEVINFO_DATA>();
                IntPtr diPtr = Marshal.AllocHGlobal(diSize);
                var di = new SP_DEVINFO_DATA();
                di.cbSize = diSize;
                Marshal.StructureToPtr(di, diPtr, false);

                IntPtr buf = Marshal.AllocHGlobal((int)req);
                try
                {
                    foreach (uint cbSize in new uint[] { 8, 6 })
                    {
                        Marshal.WriteInt32(buf, 0, (int)cbSize);
                        if (!SetupDiGetDeviceInterfaceDetailW(set, ref iid, buf, req, out _, diPtr)) continue;
                        string? p = TryPathAt(buf, 4, (int)req) ?? TryPathAt(buf, 8, (int)req);
                        if (p != null && p.Contains("vid_048d", StringComparison.OrdinalIgnoreCase)
                                   && p.Contains("pid_5702", StringComparison.OrdinalIgnoreCase))
                        {
                            result.Add(p);
                            break;
                        }
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                    Marshal.FreeHGlobal(diPtr);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
        return result;
    }

    static string? TryPathAt(IntPtr buf, int off, int maxBytes)
    {
        try
        {
            int end = off;
            int limit = off + Math.Min(maxBytes, 1024);
            while (end + 1 < limit && Marshal.ReadInt16(buf, end) != 0) end += 2;
            int chars = (end - off) / 2;
            if (chars == 0) return null;
            string s = Marshal.PtrToStringUni(buf + off, chars)!;
            return s.StartsWith("\\\\?\\") ? s : null;
        }
        catch { /* overread guard */ }
        return null;
    }

    // ------------------------------------------------------------------ interop

    sealed class Dev
    {
        public IntPtr H;
        public string Path = "";
        public bool Feature = true;

        public bool Send(byte[] payload)
        {
            var b = new byte[64];
            b[0] = RID;
            Array.Copy(payload, 0, b, 1, Math.Min(payload.Length, 63));
            return Feature ? HidD_SetFeature(H, b, 64) : WriteFile(H, b, 64, out _, IntPtr.Zero);
        }

        public byte[]? Recv()
        {
            var b = new byte[64];
            b[0] = RID;
            bool ok = Feature ? HidD_GetFeature(H, b, 64) : ReadFile(H, b, 64, out _, IntPtr.Zero);
            return ok ? b : null;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct HIDD_ATTRIBUTES { public uint Size; public ushort VendorID; public ushort ProductID; public ushort VersionNumber; }

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SP_DEVINFO_DATA
    {
        public int cbSize;
        public Guid ClassGuid;
        public int DevInst;
        public IntPtr Reserved;
    }

    [DllImport("hid.dll", SetLastError = true)]
    static extern bool HidD_SetFeature(IntPtr hDevice, byte[] lpReportBuffer, uint ReportBufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    static extern bool HidD_GetFeature(IntPtr hDevice, byte[] lpReportBuffer, uint ReportBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool WriteFile(IntPtr hFile, byte[] lpBuffer, uint nNumberOfBytesToWrite, out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    static extern bool ReadFile(IntPtr hFile, byte[] lpBuffer, uint nNumberOfBytesToRead, out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern IntPtr SetupDiGetClassDevsW(ref Guid ClassGuid, string? Enumerator, IntPtr hwndParent, uint Flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    static extern bool SetupDiEnumDeviceInterfaces(IntPtr DeviceInfoSet, IntPtr DeviceInfoData,
        ref Guid InterfaceClassGuid, uint MemberIndex, ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr DeviceInfoSet,
        ref SP_DEVICE_INTERFACE_DATA DeviceInterfaceData, IntPtr DeviceInterfaceDetailData,
        uint DeviceInterfaceDetailDataSize, out uint RequiredSize, IntPtr DeviceInfoData);

    [DllImport("setupapi.dll")]
    static extern bool SetupDiDestroyDeviceInfoList(IntPtr DeviceInfoSet);

    sealed class MarshalException : Exception
    {
        public MarshalException(string message) : base(message) { }
    }
}