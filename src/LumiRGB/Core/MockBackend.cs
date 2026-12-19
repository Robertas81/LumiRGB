using LumiRGB.Models;

namespace LumiRGB.Core;

/// <summary>
/// Simulated backend so the app is fully usable (and testable) without RGB hardware.
/// Mirrors a typical Gigabyte gaming PC: motherboard + AORUS GPU + DDR5 + ARGB strip.
/// </summary>
public sealed class MockBackend : IRgbBackend
{
    private readonly object _lock = new();
    private readonly List<MockDevice> _devices;

    public string BackendName => "Demo mode";
    public bool IsDemo => true;

    private sealed class MockDevice
    {
        public required DeviceInfo Info { get; init; }
        public required List<ZoneInfo> Zones { get; init; }
        public required List<ModeInfo> Modes { get; init; }
        public int CurrentMode;
        public int Brightness = 100;
        public int Speed = 50;
        public readonly Dictionary<int, Rgb[]> Colors = new();
    }

    public MockBackend()
    {
        static List<ModeInfo> Modes(params string[] names) =>
            names.Select((n, i) => new ModeInfo(i, n)).ToList();

        _devices = new List<MockDevice>
        {
            new()
            {
                Info = new DeviceInfo(0, "Gigabyte Z790 AORUS MASTER", "GIGABYTE", DeviceKind.Motherboard,
                    "RGB Fusion 2.0 motherboard controller", 4),
                Zones = new()
                {
                    new ZoneInfo(0, "CPU", 8),
                    new ZoneInfo(1, "DRAM", 8),
                    new ZoneInfo(2, "GPU", 6),
                    new ZoneInfo(3, "LED strips", 24),
                },
                Modes = Modes("Off", "Static", "Rainbow", "Spectrum Cycle", "Breathing", "Marquee", "Colorful"),
            },
            new()
            {
                Info = new DeviceInfo(1, "GIGABYTE GeForce RTX 4080 GAMING OC", "GIGABYTE", DeviceKind.Gpu,
                    "AORUS GeForce graphics card", 1),
                Zones = new() { new ZoneInfo(0, "GPU", 18) },
                Modes = Modes("Off", "Static", "Rainbow", "Spectrum Cycle", "Breathing", "Marquee"),
            },
            new()
            {
                Info = new DeviceInfo(2, "Trident Z5 RGB DDR5-6400", "G.SKILL", DeviceKind.Dram,
                    "DDR5 memory with RGB diffuser", 2),
                Zones = new() { new ZoneInfo(0, "Stick 1", 12), new ZoneInfo(1, "Stick 2", 12) },
                Modes = Modes("Off", "Static", "Rainbow", "Breathing"),
            },
            new()
            {
                Info = new DeviceInfo(3, "AORUS WATER-STEALTH GEN 3", "GIGABYTE", DeviceKind.LedStrip,
                    "Addressable ARGB strip", 1),
                Zones = new() { new ZoneInfo(0, "Strip", 30) },
                Modes = Modes("Off", "Static", "Rainbow", "Spectrum Cycle", "Breathing", "Marquee", "Twinkle"),
            },
        };

        // Give every zone a pleasant starting color.
        foreach (var d in _devices)
            foreach (var z in d.Zones)
                d.Colors[z.Index] = Enumerable.Range(0, z.LedCount)
                    .Select(i => Rgb.FromHsv(i * 360.0 / z.LedCount, 0.9, 0.9)).ToArray();
    }

    public IReadOnlyList<DeviceInfo> GetDevices()
    {
        lock (_lock) return _devices.Select(d => d.Info).ToList();
    }

    public ControllerData? GetController(int deviceIndex)
    {
        lock (_lock)
        {
            var d = _devices.FirstOrDefault(x => x.Info.Index == deviceIndex);
            if (d == null) return null;
            var colors = d.Colors.ToDictionary(kv => kv.Key, kv => (Rgb[])kv.Value.Clone());
            return new ControllerData
            {
                Device = d.Info,
                Zones = d.Zones,
                Modes = d.Modes,
                CurrentMode = d.CurrentMode,
                Brightness = d.Brightness,
                ZoneColors = colors
            };
        }
    }

    public void SetZoneColors(int deviceIndex, int zoneIndex, int modeIndex, IReadOnlyList<Rgb> colors)
    {
        lock (_lock)
        {
            var d = _devices.FirstOrDefault(x => x.Info.Index == deviceIndex);
            if (d == null) return;
            d.Colors[zoneIndex] = colors.ToArray();
        }
    }

    public void SetMode(int deviceIndex, int modeIndex)
    {
        lock (_lock)
        {
            var d = _devices.FirstOrDefault(x => x.Info.Index == deviceIndex);
            if (d != null) d.CurrentMode = Math.Clamp(modeIndex, 0, d.Modes.Count - 1);
        }
    }

    public void SetBrightness(int deviceIndex, int brightness)
    {
        lock (_lock)
        {
            var d = _devices.FirstOrDefault(x => x.Info.Index == deviceIndex);
            if (d != null) d.Brightness = Math.Clamp(brightness, 0, 100);
        }
    }

    public bool SetModeSpeed(int deviceIndex, int speed)
    {
        lock (_lock)
        {
            var d = _devices.FirstOrDefault(x => x.Info.Index == deviceIndex);
            if (d == null) return false;
            d.Speed = Math.Clamp(speed, 0, 100);
            return true;
        }
    }

    public void Dispose() { }
}