using System.Runtime.InteropServices;
using System.Text;
using LumiRGB.Models;

namespace LumiRGB.Core;

/// <summary>
/// Native backend for Gigabyte IT5701/IT5702 motherboard RGB controllers
/// (USB VID 048D, PID 5702): talks straight to the chip over Windows HID feature
/// reports (report id 0xCC) — no OpenRGB, no kernel driver, no external process.
/// <para>
/// Protocol reverse-engineered from GCC's RgbMotherboard module and cross-checked
/// against OpenRGB's GigabyteRGBFusion2USBController, then verified live on a
/// B650 EAGLE AX (IT5701, fw 8.0.38.2): the ARGB_V2 headers are driven by per-LED
/// "strip data" packets, and the chip's built-in effect generator must be switched
/// off first (0x32), otherwise firmware effects override direct frames.
/// </para>
/// </summary>
public sealed class GigabyteHidBackend : IRgbBackend
{
    private const byte Rid = 0xCC;

    /// <summary>Max LEDs per strip-data packet (OpenRGB's PktRGB.leds[19]).</summary>
    private const int LedsPerPacket = 19;

    /// <summary>
    /// LED count reported for every ARGB zone. The verified light on this board is a
    /// parallel-wired fan/strip (one uniform colour), and 19 LEDs is exactly one
    /// packet's worth; extra slots are ignored by the hardware.
    /// </summary>
    private const int ZoneLedCount = LedsPerPacket;

    private sealed class ZoneDef
    {
        public required string Name;
        public required byte Header;     // strip-data packet header byte (0x58 / 0x59 / …)
        public required int CalOffset;   // info-report offset of this strip's byte-order calibration
    }

    private sealed class BoardDevice
    {
        public required string Name;
        public required ZoneDef[] Zones;
        public Rgb[][] ZoneColors = Array.Empty<Rgb[]>();
        public int Brightness = 100;     // 0..100, applied in software (strip path has no brightness field)
    }

    private readonly List<BoardDevice> _devices = new();
    private readonly object _stateLock = new();
    private readonly object _ioLock = new();

    private IntPtr _handle = new(-1);
    private bool _useFeature = true;
    private byte[] _info = Array.Empty<byte>();   // 0x60 info report (firmware, calibration)
    private DateTime _lastWarnUtc = DateTime.MinValue;

    public string BackendName => "Gigabyte IT5701 (native HID)";
    public bool IsDemo => false;

    /// <summary>Live connection progress for the status bar.</summary>
    public event Action<string>? Progress;

    // ------------------------------------------------------------------ connect

    public bool Connect()
    {
        try
        {
            // Reconnect safety: drop any previous handle and device list first.
            if (_handle != new IntPtr(-1))
            {
                try { CloseHandle(_handle); } catch { /* ignore */ }
                _handle = new IntPtr(-1);
            }
            _devices.Clear();

            Progress?.Invoke("Looking for the motherboard RGB controller (IT5701, USB HID)…");

            List<string> paths = EnumerateHidPaths();
            if (paths.Count == 0)
            {
                Progress?.Invoke("No Gigabyte RGB controller interface found.");
                return false;
            }

            foreach (string path in paths)
            {
                IntPtr h = CreateFileW(path, 0xC0000000, 3, IntPtr.Zero, 3, 0x80, IntPtr.Zero);
                if (h == new IntPtr(-1)) continue;

                foreach (bool feature in new[] { true, false })
                {
                    _handle = h;
                    _useFeature = feature;

                    byte[]? r = ReadInfo();
                    if (r != null && LooksValid(r))
                    {
                        _info = r;
                        Initialize();
                        BuildDevice();

                        BackendLog.Info($"motherboard: connected via {(feature ? "feature reports" : "output reports")} — {DescribeInfo(r)}");
                        Progress?.Invoke($"Motherboard RGB controller ready — {DescribeInfo(r)}.");
                        return true;
                    }
                }

                CloseHandle(h);
            }

            _handle = new IntPtr(-1);
            Progress?.Invoke("Controller interface found but it did not answer the 0x60 info command.");
            return false;
        }
        catch (Exception ex)
        {
            BackendLog.Error("GigabyteHidBackend.Connect failed", ex);
            Progress?.Invoke($"Motherboard backend error: {ex.Message}");
            return false;
        }
    }

    /// <summary>
    /// Puts the controller into the verified working state:
    /// beat off, built-in effect generators off on both ARGB headers (addressable mode —
    /// without this, firmware effects override our frames) and the strip LED count set
    /// to the 256-LED division.
    /// </summary>
    private void Initialize()
    {
        Send(new byte[] { 0x31, 0x00 });            // EnableBeat(false)
        Send(new byte[] { 0x32, 0x03 });            // built-in effects OFF for ARGB headers 1+2
        Send(new byte[] { 0x34, 0x22, 0x22, 0x22 }); // led count: 256-LED division, all strips
    }

    private void BuildDevice()
    {
        var zones = new[]
        {
            // Verified live: this header drives the connected fan/strip.
            new ZoneDef { Name = "ARGB_V2_2",   Header = 0x59, CalOffset = 48 }, // cal_strip1
            new ZoneDef { Name = "ARGB_V2_1/3", Header = 0x58, CalOffset = 44 }, // cal_strip0
        };

        _devices.Add(new BoardDevice
        {
            Name = "Gigabyte Motherboard RGB",
            Zones = zones,
            ZoneColors = zones
                .Select(_ => Enumerable.Repeat(new Rgb(255, 255, 255), ZoneLedCount).ToArray())
                .ToArray(),
        });
    }

    private static string DescribeInfo(byte[] info)
    {
        if (info.Length < 64) return "IT5701 ARGB controller";
        string fw = $"{info[4]}.{info[5]}.{info[6]}.{info[7]}";
        string product = Encoding.ASCII.GetString(info, 12, 28).TrimEnd('\0');
        return string.IsNullOrWhiteSpace(product)
            ? $"IT5701 ARGB controller (fw {fw})"
            : $"{product} (fw {fw})";
    }

    // ------------------------------------------------------------------ IRgbBackend

    public IReadOnlyList<DeviceInfo> GetDevices()
    {
        lock (_stateLock)
        {
            return _devices.Select((d, i) => new DeviceInfo(
                Index: i,
                Name: d.Name,
                Vendor: "Gigabyte",
                Kind: DeviceKind.Motherboard,
                Description: DescribeInfo(_info),
                NumZones: d.Zones.Length)).ToArray();
        }
    }

    public ControllerData? GetController(int deviceIndex)
    {
        lock (_stateLock)
        {
            if (deviceIndex < 0 || deviceIndex >= _devices.Count) return null;
            var d = _devices[deviceIndex];
            return new ControllerData
            {
                Device = new DeviceInfo(
                    Index: deviceIndex,
                    Name: d.Name,
                    Vendor: "Gigabyte",
                    Kind: DeviceKind.Motherboard,
                    Description: DescribeInfo(_info),
                    NumZones: d.Zones.Length),
                Zones = d.Zones.Select((z, i) => new ZoneInfo(i, z.Name, ZoneLedCount)).ToArray(),
                Modes = new[] { new ModeInfo(0, "Direct") },
                CurrentMode = 0,
                Brightness = d.Brightness,
                ZoneColors = d.ZoneColors
                    .Select((colors, i) => (i, colors))
                    .ToDictionary(k => k.Item1, v => v.Item2),
            };
        }
    }

    public void SetZoneColors(int deviceIndex, int zoneIndex, int modeIndex, IReadOnlyList<Rgb> colors)
    {
        BoardDevice? device = null;
        ZoneDef? zone = null;
        Rgb[]? stored = null;

        lock (_stateLock)
        {
            if (deviceIndex < 0 || deviceIndex >= _devices.Count) return;
            device = _devices[deviceIndex];
            if (zoneIndex < 0 || zoneIndex >= device.Zones.Length || colors.Count == 0) return;
            zone = device.Zones[zoneIndex];

            stored = new Rgb[ZoneLedCount];
            for (int i = 0; i < ZoneLedCount; i++)
                stored[i] = i < colors.Count ? colors[i] : colors[^1];
            device.ZoneColors[zoneIndex] = stored;
        }

        if (device != null && zone != null && stored != null)
            SendZone(device, zone, stored);
    }

    public void SetAllZoneColors(int deviceIndex, int modeIndex, IReadOnlyList<Rgb[]> zoneColors)
    {
        BoardDevice? device = null;

        lock (_stateLock)
        {
            if (deviceIndex < 0 || deviceIndex >= _devices.Count) return;
            device = _devices[deviceIndex];

            for (int z = 0; z < device.Zones.Length && z < zoneColors.Count; z++)
            {
                var src = zoneColors[z];
                if (src.Length == 0) continue;
                var stored = new Rgb[ZoneLedCount];
                for (int i = 0; i < ZoneLedCount; i++)
                    stored[i] = i < src.Length ? src[i] : src[^1];
                device.ZoneColors[z] = stored;
            }
        }

        if (device == null) return;
        for (int z = 0; z < device.Zones.Length; z++)
            SendZone(device, device.Zones[z], device.ZoneColors[z]);
    }

    /// <summary>The strip-data path only implements Direct; there is nothing to switch.</summary>
    public void SetMode(int deviceIndex, int modeIndex) { }

    public void SetBrightness(int deviceIndex, int brightness)
    {
        BoardDevice? device = null;

        lock (_stateLock)
        {
            if (deviceIndex < 0 || deviceIndex >= _devices.Count) return;
            device = _devices[deviceIndex];
            device.Brightness = Math.Clamp(brightness, 0, 100);
        }

        if (device == null) return;
        for (int z = 0; z < device.Zones.Length; z++)
            SendZone(device, device.Zones[z], device.ZoneColors[z]);
    }

    /// <summary>Speed is meaningless on the raw per-LED path (the app animates effects itself).</summary>
    public bool SetModeSpeed(int deviceIndex, int speed) => false;

    // ------------------------------------------------------------------ wire protocol

    /// <summary>
    /// Sends one zone's colours as chunked strip-data packets: header byte, u16 byte
    /// offset, u8 byte count, then up to 19 LEDs of per-LED data in the strip's
    /// calibrated byte order. Mirrors OpenRGB's SetStripColors exactly.
    /// </summary>
    private void SendZone(BoardDevice device, ZoneDef zone, Rgb[] colors)
    {
        (int r, int g, int b) order = GetByteOrder(zone.CalOffset);
        double f = device.Brightness / 100.0;

        int sentData = 0;
        for (int i = 0; i < colors.Length; i += LedsPerPacket)
        {
            int n = Math.Min(LedsPerPacket, colors.Length - i);

            var pkt = new byte[64];
            pkt[0] = Rid;
            pkt[1] = zone.Header;
            pkt[2] = (byte)sentData;
            pkt[3] = (byte)(sentData >> 8);
            pkt[4] = (byte)(n * 3);

            for (int j = 0; j < n; j++)
            {
                Rgb c = colors[i + j];
                int off = 5 + j * 3;
                pkt[off + order.r] = (byte)(c.R * f);
                pkt[off + order.g] = (byte)(c.G * f);
                pkt[off + order.b] = (byte)(c.B * f);
            }

            SendPacket(pkt);
            sentData += n * 3;
        }
    }

    /// <summary>
    /// Decodes a strip calibration word: byte0 = B position, byte1 = G position,
    /// byte2 = R position (positions 0..2 within each LED triplet), byte3 reserved 0.
    /// Falls back to GRB (what this board reports) when the word is unusable.
    /// </summary>
    private (int r, int g, int b) GetByteOrder(int calOffset)
    {
        if (_info.Length > calOffset + 3)
        {
            uint v = (uint)(_info[calOffset]
                          | (_info[calOffset + 1] << 8)
                          | (_info[calOffset + 2] << 16)
                          | (_info[calOffset + 3] << 24));
            int boR = (int)((v >> 16) & 0xFF);
            int boG = (int)((v >> 8) & 0xFF);
            int boB = (int)(v & 0xFF);
            bool ok = ((v >> 24) & 0xFF) == 0 && boR < 3 && boG < 3 && boB < 3
                      && boR != boG && boR != boB && boG != boB;
            if (ok) return (boR, boG, boB);
        }
        return (1, 0, 2); // GRB
    }

    private bool Send(byte[] payload)
    {
        var b = new byte[64];
        b[0] = Rid;
        Array.Copy(payload, 0, b, 1, Math.Min(payload.Length, 63));

        lock (_ioLock)
        {
            return _useFeature
                ? HidD_SetFeature(_handle, b, 64)
                : WriteFile(_handle, b, 64, out _, IntPtr.Zero);
        }
    }

    private byte[]? Recv()
    {
        var b = new byte[64];
        b[0] = Rid;

        lock (_ioLock)
        {
            bool ok = _useFeature
                ? HidD_GetFeature(_handle, b, 64)
                : ReadFile(_handle, b, 64, out _, IntPtr.Zero);
            return ok ? b : null;
        }
    }

    private byte[]? ReadInfo()
    {
        if (!Send(new byte[] { 0x60, 0x00 })) return null;
        Thread.Sleep(10);
        return Recv();
    }

    private void SendPacket(byte[] pkt)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            bool ok;
            lock (_ioLock)
            {
                ok = _useFeature
                    ? HidD_SetFeature(_handle, pkt, 64)
                    : WriteFile(_handle, pkt, 64, out _, IntPtr.Zero);
            }
            if (ok) return;
            Thread.Sleep(5);
        }

        DateTime now = DateTime.UtcNow;
        if ((now - _lastWarnUtc).TotalSeconds >= 2.0)
        {
            _lastWarnUtc = now;
            BackendLog.Warn("motherboard: HID report failed after 3 attempts (is the board powered on?)");
        }
    }

    private static bool LooksValid(byte[] r)
    {
        if (r[0] != Rid) return false;
        // firmware bytes non-zero, or a printable product string
        if (r[4] != 0 || r[5] != 0 || r[6] != 0 || r[7] != 0) return true;
        for (int i = 12; i < 40; i++)
            if (r[i] != 0 && (r[i] < 0x20 || r[i] > 0x7E)) return false;
        return false;
    }

    // ------------------------------------------------------------------ HID enumeration

    private static List<string> EnumerateHidPaths()
    {
        Guid hidGuid = new("4d1e55b2-f16f-11cf-88cb-001111000030"); // HID_GUID

        IntPtr set = SetupDiGetClassDevsW(ref hidGuid, null, IntPtr.Zero, 0x12); // DIGCF_PRESENT | DIGCF_DEVICEINTERFACE
        if (set == new IntPtr(-1))
            throw new InvalidOperationException("SetupDiGetClassDevsW failed: " + Marshal.GetLastWin32Error());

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
                        if (p != null
                            && p.Contains("vid_048d", StringComparison.OrdinalIgnoreCase)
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

    private static string? TryPathAt(IntPtr buf, int off, int maxBytes)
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
        catch
        {
            /* over-read guard */
        }
        return null;
    }

    // ------------------------------------------------------------------ interop

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVICE_INTERFACE_DATA
    {
        public int cbSize;
        public Guid InterfaceClassGuid;
        public int Flags;
        public IntPtr Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SP_DEVINFO_DATA
    {
        public int cbSize;
        public Guid ClassGuid;
        public int DevInst;
        public IntPtr Reserved;
    }

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_SetFeature(IntPtr hDevice, byte[] lpReportBuffer, uint reportBufferLength);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetFeature(IntPtr hDevice, byte[] lpReportBuffer, uint reportBufferLength);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr CreateFileW(string lpFileName, uint dwDesiredAccess, uint dwShareMode,
        IntPtr lpSecurityAttributes, uint dwCreationDisposition, uint dwFlagsAndAttributes, IntPtr hTemplateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr hObject);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(IntPtr hFile, byte[] lpBuffer, uint nNumberOfBytesToWrite,
        out uint lpNumberOfBytesWritten, IntPtr lpOverlapped);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadFile(IntPtr hFile, byte[] lpBuffer, uint nNumberOfBytesToRead,
        out uint lpNumberOfBytesRead, IntPtr lpOverlapped);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevsW(ref Guid classGuid, string? enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData,
        ref Guid interfaceClassGuid, uint memberIndex, ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetailW(IntPtr deviceInfoSet,
        ref SP_DEVICE_INTERFACE_DATA deviceInterfaceData, IntPtr deviceInterfaceDetailData,
        uint deviceInterfaceDetailDataSize, out uint requiredSize, IntPtr deviceInfoData);

    [DllImport("setupapi.dll")]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    public void Dispose()
    {
        IntPtr h = _handle;
        _handle = new IntPtr(-1);
        if (h != IntPtr.Zero && h != new IntPtr(-1))
        {
            try { CloseHandle(h); } catch { /* ignore */ }
        }
    }
}