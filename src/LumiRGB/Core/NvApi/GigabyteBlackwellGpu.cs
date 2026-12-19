using LumiRGB.Models;

namespace LumiRGB.Core.NvApi;

/// <summary>LED wiring layouts used by Gigabyte's RGB Fusion 2 Blackwell GPU controllers.</summary>
internal enum GpuLayout
{
    SingleZone = 0,        // Eagle / Aero cards: one "Side" zone
    Gaming = 1,            // Gaming OC / AORUS Master 5090: Right fan, Left fan, Center fan, Side
    Waterforce = 2,        // XTREME WATERFORCE: Waterblock, Backplate
    AorusWaterforce = 3,   // AORUS Waterforce: Bottom Logo, Radiator Fans, Top Logo, Side Logo
    AorusMaster5080 = 4,   // AORUS 5080 MASTER: 3 fans x 8 LEDs + Side Logo + Top Logo
    AorusMaster5090DV2Ice = 5,
}

/// <summary>A recognized GPU model: PCI IDs plus its LED wiring layout.</summary>
internal sealed record GpuModel(string Name, uint DeviceId, uint SubDeviceId, GpuLayout Layout);

/// <summary>How a mode consumes color data.</summary>
internal enum FusionColorMode
{
    None,          // controller animates its own colors (Color Cycle, Wave)
    PerLed,        // per-zone LED colors are honored
    ModeSpecific,  // controller uses its own built-in palette
}

internal sealed record GpuMode(string Name, byte Value, bool HasSpeed, bool HasBrightness, FusionColorMode ColorMode);

internal sealed record GpuZone(string Name, int LedCount);

/// <summary>
/// Port of OpenRGB's GigabyteRGBFusion2BlackwellGPU driver: PCI model table, zone/mode
/// definitions and the 64-byte I2C packet layout used by RTX 50-series Gigabyte cards.
/// Packet diagram (from OpenRGB's source):
///   TYPE 0x01 MODE SPD BRT R G B 00 ZONE SZ 00 [R G B]...
///   type 0x12 = register-mode write (max ~9 updates/s), 0x16 = register-color ("Direct", faster)
///   color payload starts at offset 12 (offset 11 on the two AORUS MASTER layouts)
/// </summary>
internal static class GigabyteBlackwellGpu
{
    public const uint NvidiaVendorId = 0x10DE;
    public const uint GigabyteSubsystemVendor = 0x1458;
    public const byte I2cDeviceAddress = 0x75;

    // Register types
    private const byte RegMode = 0x12;
    private const byte RegColor = 0x16;
    private const byte SaveConfigType = 0x13;

    // Modes
    internal const byte ModeDirect = 0x00;
    internal const byte ModeStatic = 0x01;
    internal const byte ModeBreathing = 0x02;
    internal const byte ModeFlashing = 0x03;
    internal const byte ModeDualFlashing = 0x04;
    internal const byte ModeColorCycle = 0x05;
    internal const byte ModeWave = 0x06;
    internal const byte ModeGradient = 0x07;
    internal const byte ModeColorShift = 0x08;
    internal const byte ModeDazzle = 0x0A;
    internal const byte ModeClaws = 0x0C;

    // Speed / brightness ranges (device-native quantization)
    internal const byte SpeedSlowest = 0x01;
    internal const byte SpeedNormal = 0x03;
    internal const byte SpeedFastest = 0x06;
    internal const byte BrightnessMin = 0x01;
    internal const byte BrightnessMax = 0x0A;

    private const int AorusMasterFanLeds = 8;

    /// <summary>
    /// All NVIDIA Gigabyte RTX 50-series cards recognized by OpenRGB's Blackwell detector
    /// (22 entries; the AMD RX 9070 entries use a different I2C bus and are out of scope).
    /// </summary>
    public static readonly GpuModel[] Models =
    {
        new("Gigabyte AORUS GeForce RTX 5080 MASTER ICE",   0x2C02, 0x418C, GpuLayout.AorusMaster5080),
        new("Gigabyte AORUS GeForce RTX 5080 MASTER",       0x2C02, 0x4178, GpuLayout.AorusMaster5080),
        new("Gigabyte AORUS GeForce RTX 5080 XTREME WATERFORCE", 0x2C02, 0x418A, GpuLayout.AorusWaterforce),
        new("Gigabyte AORUS GeForce RTX 5090 D V2 MASTER ICE", 0x2B8C, 0x41CA, GpuLayout.AorusMaster5090DV2Ice),
        new("Gigabyte AORUS GeForce RTX 5090 MASTER ICE",   0x2B85, 0x4199, GpuLayout.Gaming),
        new("Gigabyte AORUS GeForce RTX 5090 MASTER",       0x2B85, 0x416E, GpuLayout.Gaming),
        new("Gigabyte GeForce RTX 5060 Ti Aero OC",         0x2D04, 0x4192, GpuLayout.SingleZone),
        new("Gigabyte GeForce RTX 5060 Ti Gaming OC",       0x2D04, 0x4191, GpuLayout.SingleZone),
        new("Gigabyte GeForce RTX 5070 Aero OC",            0x2F04, 0x4184, GpuLayout.SingleZone),
        new("Gigabyte GeForce RTX 5070 Eagle OC ICE",       0x2F04, 0x4185, GpuLayout.SingleZone),
        new("Gigabyte GeForce RTX 5070 Eagle OC",           0x2F04, 0x417D, GpuLayout.SingleZone),
        new("Gigabyte GeForce RTX 5070 Gaming OC",          0x2F04, 0x4174, GpuLayout.Gaming),
        new("Gigabyte GeForce RTX 5070 Ti Aero OC",         0x2C05, 0x417F, GpuLayout.SingleZone),
        new("Gigabyte GeForce RTX 5070 Ti Eagle OC ICE",    0x2C05, 0x4182, GpuLayout.SingleZone),
        new("Gigabyte GeForce RTX 5070 Ti Eagle OC",        0x2C05, 0x4180, GpuLayout.SingleZone),
        new("Gigabyte GeForce RTX 5070 Ti Gaming OC",       0x2C05, 0x4181, GpuLayout.Gaming),
        new("Gigabyte GeForce RTX 5080 Aero OC",            0x2C02, 0x4179, GpuLayout.SingleZone),
        new("Gigabyte GeForce RTX 5080 Gaming OC",          0x2C02, 0x4176, GpuLayout.Gaming),
        new("Gigabyte GeForce RTX 5080 XTREME WATERFORCE",  0x2C02, 0x418B, GpuLayout.Waterforce),
        new("Gigabyte GeForce RTX 5090 Gaming OC",          0x2B85, 0x416F, GpuLayout.Gaming),
        new("Gigabyte GeForce RTX 5090 XTREME WATERFORCE WB", 0x2B85, 0x4172, GpuLayout.Waterforce),
        new("Gigabyte GeForce RTX 5090 XTREME WATERFORCE",  0x2B85, 0x4171, GpuLayout.Gaming),
    };

    public static GpuModel? Match(uint deviceId, uint subSystemId)
    {
        foreach (var m in Models)
        {
            if (m.DeviceId == deviceId && m.SubDeviceId == subSystemId)
                return m;
        }
        return null;
    }

    /// <summary>UI-visible zones (name + LED count) for a layout.</summary>
    public static GpuZone[] GetZones(GpuLayout layout) => layout switch
    {
        GpuLayout.SingleZone => new[] { new GpuZone("Side", 1) },
        GpuLayout.Gaming => new[]
        {
            new GpuZone("Right fan", 1),
            new GpuZone("Left fan", 1),
            new GpuZone("Center fan", 1),
            new GpuZone("Side", 1),
        },
        GpuLayout.Waterforce => new[]
        {
            new GpuZone("Waterblock", 1),
            new GpuZone("Backplate", 1),
        },
        GpuLayout.AorusWaterforce => new[]
        {
            new GpuZone("Bottom Logo", 1),
            new GpuZone("Radiator Fans", 1),
            new GpuZone("Top Logo", 1),
            new GpuZone("Side Logo", 1),
        },
        GpuLayout.AorusMaster5080 => new[]
        {
            new GpuZone("Right Fan", AorusMasterFanLeds),
            new GpuZone("Left Fan", AorusMasterFanLeds),
            new GpuZone("Middle Fan", AorusMasterFanLeds),
            new GpuZone("Side Logo", 1),
            new GpuZone("Top Logo", 1),
        },
        GpuLayout.AorusMaster5090DV2Ice => new[]
        {
            new GpuZone("Right Fan", 1),
            new GpuZone("Left Fan", 1),
            new GpuZone("Middle Fan", 1),
            new GpuZone("Backplate", 1),
            new GpuZone("Side Logo", 1),
        },
        _ => Array.Empty<GpuZone>(),
    };

    /// <summary>
    /// How many hardware zone packets to send per frame — GCC sends more packets than the
    /// UI has zones on some layouts; OpenRGB replicates that behavior.
    /// </summary>
    public static int HardwareZoneCount(GpuLayout layout) => layout switch
    {
        GpuLayout.SingleZone => 1,
        GpuLayout.Gaming => 6,
        GpuLayout.Waterforce => 3,
        GpuLayout.AorusWaterforce => 5,   // hardware zone 0 does not exist on the card
        GpuLayout.AorusMaster5080 => 6,   // hardware zones 4+5 both address UI zone 4
        GpuLayout.AorusMaster5090DV2Ice => 6,
        _ => 0,
    };

    /// <summary>Maps a hardware zone index to the UI zone it drives (OpenRGB's mapping).</summary>
    public static int UiZoneForHardware(GpuLayout layout, int hardwareZone)
    {
        if (layout == GpuLayout.AorusWaterforce)
            return hardwareZone - 1;                       // hardware 1..4 -> UI 0..3 (0 skipped)
        if ((layout == GpuLayout.AorusMaster5080 || layout == GpuLayout.AorusMaster5090DV2Ice)
            && hardwareZone == 5)
            return hardwareZone - 1;                       // hardware 5 -> UI 4
        return hardwareZone;
    }

    /// <summary>Modes available for a layout, mirroring OpenRGB's constructor filtering.</summary>
    public static GpuMode[] GetModes(GpuLayout layout)
    {
        var modes = new List<GpuMode>
        {
            new("Static",       ModeStatic,       false, true,  FusionColorMode.PerLed),
            new("Direct",       ModeDirect,       false, true,  FusionColorMode.PerLed),
            new("Pulse",        ModeBreathing,    true,  false, FusionColorMode.PerLed),
            new("Flash",        ModeFlashing,     true,  true,  FusionColorMode.PerLed),
            new("Double Flash", ModeDualFlashing, true,  true,  FusionColorMode.PerLed),
            new("Color Cycle",  ModeColorCycle,   true,  true,  FusionColorMode.None),
        };

        if (layout != GpuLayout.SingleZone)
        {
            modes.Add(new GpuMode("Wave",       ModeWave,       true, true, FusionColorMode.None));
            modes.Add(new GpuMode("Gradient",   ModeGradient,   true, true, FusionColorMode.PerLed));
            modes.Add(new GpuMode("Color Shift", ModeColorShift, true, true, FusionColorMode.ModeSpecific));

            if (layout != GpuLayout.AorusWaterforce)
                modes.Add(new GpuMode("Dazzle", ModeDazzle, true, true, FusionColorMode.ModeSpecific));
        }

        if (layout == GpuLayout.AorusMaster5080)
            modes.Add(new GpuMode("Claws", ModeClaws, true, true, FusionColorMode.ModeSpecific));

        return modes.ToArray();
    }

    /// <summary>
    /// Builds one 64-byte zone packet. <paramref name="zoneColor"/> is the zone's last
    /// solid color (goes into the fixed header); <paramref name="colors"/> carries the
    /// per-LED payload when numberOfColors &gt; 0.
    /// </summary>
    public static byte[] BuildZonePacket(byte mode, byte speed, byte brightness, Rgb zoneColor,
                                         int hardwareZone, Rgb[]? colors, GpuLayout layout)
    {
        // OpenRGB: Direct mode uses the fast register-color path (0x16); everything else
        // goes through the mode register (0x12, throttled to ~9 updates/s by the controller).
        byte type = mode == ModeDirect ? RegColor : RegMode;

        // Controller quirks replicated from OpenRGB's SetZone():
        if (mode == ModeBreathing)
            brightness = BrightnessMax;
        if (layout == GpuLayout.AorusMaster5090DV2Ice && mode == ModeDirect)
            mode = ModeStatic;

        var pkt = new byte[64];
        pkt[0] = type;
        pkt[1] = 0x01;
        pkt[2] = mode;
        pkt[3] = speed;
        pkt[4] = brightness;
        pkt[5] = zoneColor.R;
        pkt[6] = zoneColor.G;
        pkt[7] = zoneColor.B;
        pkt[8] = 0x00;
        pkt[9] = (byte)hardwareZone;

        int colorOffset = (layout == GpuLayout.AorusMaster5080 || layout == GpuLayout.AorusMaster5090DV2Ice) ? 11 : 12;

        if (colors != null && colors.Length > 0)
        {
            pkt[10] = (byte)colors.Length;
            int pos = colorOffset;
            foreach (var c in colors)
            {
                if (pos + 2 >= pkt.Length) break;
                pkt[pos++] = c.R;
                pkt[pos++] = c.G;
                pkt[pos++] = c.B;
            }
        }

        return pkt;
    }

    /// <summary>Persist-to-firmware packet (0x13) — equivalent of OpenRGB's SaveConfig().</summary>
    public static byte[] BuildSaveConfigPacket()
    {
        var pkt = new byte[64];
        pkt[0] = SaveConfigType;
        pkt[1] = 0x01;
        return pkt;
    }

    /// <summary>Maps a UI brightness (0..100) to the device's 1..10 range.</summary>
    public static byte MapBrightness(int brightness)
    {
        int b = BrightnessMin + (int)Math.Round(brightness / 100.0 * (BrightnessMax - BrightnessMin));
        return (byte)Math.Clamp(b, BrightnessMin, BrightnessMax);
    }

    /// <summary>Maps a UI speed (0..100) to the device's 1..6 range.</summary>
    public static byte MapSpeed(int speed)
    {
        int s = SpeedSlowest + (int)Math.Round(speed / 100.0 * (SpeedFastest - SpeedSlowest));
        return (byte)Math.Clamp(s, SpeedSlowest, SpeedFastest);
    }
}