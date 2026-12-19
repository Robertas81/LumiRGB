using System.Windows.Media;

namespace LumiRGB.Models;

public enum DeviceKind
{
    Unknown = 0,
    Motherboard,
    Gpu,
    Dram,
    Keyboard,
    Mouse,
    Headset,
    Peripheral,
    LedStrip,
    Other
}

public enum EffectKind
{
    Rainbow,
    RainbowWave,
    ColorCycle,
    Breathing,
    SpectrumSweep,
    Twinkle,
    Marquee
}

public readonly record struct Rgb(byte R, byte G, byte B)
{
    public Color ToColor() => Color.FromRgb(R, G, B);
    public static Rgb FromColor(Color c) => new(c.R, c.G, c.B);

    public static Rgb FromHsv(double h, double s, double v)
    {
        var c = ColorUtil.FromHsv(h, s, v);
        return new Rgb(c.R, c.G, c.B);
    }
}

public static class ColorUtil
{
    /// <summary>h in [0,360), s and v in [0,1].</summary>
    public static Color FromHsv(double h, double s, double v)
    {
        h = ((h % 360) + 360) % 360;
        double c = v * s;
        double x = c * (1 - Math.Abs((h / 60) % 2 - 1));
        double m = v - c;
        double r, g, b;
        if (h < 60) (r, g, b) = (c, x, 0);
        else if (h < 120) (r, g, b) = (x, c, 0);
        else if (h < 180) (r, g, b) = (0, c, x);
        else if (h < 240) (r, g, b) = (0, x, c);
        else if (h < 300) (r, g, b) = (x, 0, c);
        else (r, g, b) = (c, 0, x);
        return Color.FromRgb(
            (byte)Math.Round((r + m) * 255),
            (byte)Math.Round((g + m) * 255),
            (byte)Math.Round((b + m) * 255));
    }

    public static (double H, double S, double V) ToHsv(Color c)
    {
        double max = Math.Max(c.R, Math.Max(c.G, c.B)) / 255.0;
        double min = Math.Min(c.R, Math.Min(c.G, c.B)) / 255.0;
        double delta = max - min;
        double h = 0;
        if (delta > 0.0001)
        {
            double rr = (max - c.R / 255.0) / delta;
            double gg = (max - c.G / 255.0) / delta;
            double bb = (max - c.B / 255.0) / delta;
            if (max == c.R / 255.0) h = bb - gg;
            else if (max == c.G / 255.0) h = 2.0 + rr - bb;
            else h = 4.0 + gg - rr;
            h *= 60;
            if (h < 0) h += 360;
        }
        double s = max <= 0.0001 ? 0 : delta / max;
        return (h, s, max);
    }
}

public record DeviceInfo(int Index, string Name, string Vendor, DeviceKind Kind, string Description, int NumZones)
{
    public char KindInitial => Kind switch
    {
        DeviceKind.Motherboard => 'M',
        DeviceKind.Gpu => 'G',
        DeviceKind.Dram => 'D',
        DeviceKind.Keyboard => 'K',
        DeviceKind.Mouse => 'M',
        DeviceKind.Headset => 'H',
        DeviceKind.LedStrip => 'S',
        _ => '•'
    };

    public string KindLabel => Kind switch
    {
        DeviceKind.Motherboard => "Motherboard",
        DeviceKind.Gpu => "Graphics card",
        DeviceKind.Dram => "Memory",
        DeviceKind.Keyboard => "Keyboard",
        DeviceKind.Mouse => "Mouse",
        DeviceKind.Headset => "Headset",
        DeviceKind.Peripheral => "Peripheral",
        DeviceKind.LedStrip => "LED strip",
        _ => "Device"
    };
}

public record ZoneInfo(int Index, string Name, int LedCount);

public record ModeInfo(int Index, string Name);

public class ControllerData
{
    public required DeviceInfo Device { get; init; }
    public required IReadOnlyList<ZoneInfo> Zones { get; init; }
    public required IReadOnlyList<ModeInfo> Modes { get; init; }
    public int CurrentMode { get; set; }
    public int Brightness { get; set; } = 100;
    public Dictionary<int, Rgb[]> ZoneColors { get; set; } = new();
}

public static class DeviceKindIcons
{
    public static string Glyph(DeviceKind kind) => kind switch
    {
        DeviceKind.Motherboard => "\uE950", // circuit-board-ish
        DeviceKind.Gpu => "\uE7F4",
        DeviceKind.Dram => "\uE968",
        DeviceKind.Keyboard => "\uE765",
        DeviceKind.Mouse => "\uE96C",
        DeviceKind.Headset => "\uE77D",
        DeviceKind.LedStrip => "\uE706",
        _ => "\uE7EE"
    };
}