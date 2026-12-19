using System.Threading;
using LumiRGB.Core;
using LumiRGB.Models;

namespace LumiRGB.Services;

/// <summary>
/// Drives software RGB effects (rainbow, wave, breathing, ...) by streaming full LED
/// frames to the backend at ~30 FPS. Works with any connected device — Gigabyte GPUs
/// (NVAPI) and motherboard ARGB headers (native HID) included.
/// </summary>
public sealed class EffectEngine : IDisposable
{
    private readonly BackendManager _manager;
    private readonly System.Threading.Timer? _timer;
    private readonly List<Target> _targets = new();
    private readonly object _lock = new();
    private readonly DateTime _start = DateTime.UtcNow;
    private EffectKind _kind;
    private double _speed = 0.5; // 0..1
    private volatile bool _running;

    private sealed record Target(DeviceInfo Device, List<(int Zone, int LedCount, int Offset)> Zones);

    public event Action? StateChanged;

    public EffectEngine(BackendManager manager)
    {
        _manager = manager;
        _timer = new System.Threading.Timer(Tick, null, Timeout.Infinite, Timeout.Infinite);
    }

    public bool IsRunning { get { lock (_lock) return _running; } }
    public EffectKind? ActiveKind { get; private set; }

    public void Start(EffectKind kind, double speed01)
    {
        lock (_lock)
        {
            _kind = kind;
            _speed = Math.Clamp(speed01, 0, 1);
            BuildTargets();
            _running = true;
            ActiveKind = kind;
        }
        _timer?.Change(0, 33);
        StateChanged?.Invoke();
    }

    public void Stop()
    {
        lock (_lock)
        {
            _running = false;
            ActiveKind = null;
        }
        _timer?.Change(Timeout.Infinite, Timeout.Infinite);
        StateChanged?.Invoke();
    }

    public void UpdateSpeed(double speed01)
    {
        lock (_lock) _speed = Math.Clamp(speed01, 0, 1);
    }

    private void BuildTargets()
    {
        _targets.Clear();
        var backend = _manager.Current;
        if (backend == null) return;

        foreach (var device in backend.GetDevices())
        {
            var controller = backend.GetController(device.Index);
            if (controller == null) continue;
            int offset = 0;
            var zones = new List<(int, int, int)>();
            foreach (var zone in controller.Zones)
            {
                zones.Add((zone.Index, zone.LedCount, offset));
                offset += zone.LedCount;
            }
            if (zones.Count > 0)
                _targets.Add(new Target(device, zones));
        }
    }

    private void Tick(object? state)
    {
        EffectKind kind;
        double speed;
        List<Target> targets;
        lock (_lock)
        {
            if (!_running) return;
            kind = _kind;
            speed = _speed;
            // Snapshot the target list: Start/BuildTargets replaces entries on the UI
            // thread, and enumerating it here while that happens throws.
            targets = _targets.ToList();
        }

        var backend = _manager.Current;
        if (backend == null) return;

        double t = (DateTime.UtcNow - _start).TotalSeconds;
        double rate = 0.25 + speed * 1.75; // cycles-ish per second

        try
        {
            foreach (var target in targets)
            {
                // Compute every zone's colors, then push ONE combined frame per device.
                // Backends with a paced writer coalesce bursts; per-zone calls would multiply
                // I2C traffic and overflow the controller (visible as LED flicker).
                var frame = new Rgb[target.Zones.Count][];
                for (int z = 0; z < target.Zones.Count; z++)
                {
                    var (zone, ledCount, offset) = target.Zones[z];
                    var colors = new Rgb[ledCount];
                    for (int i = 0; i < ledCount; i++)
                        colors[i] = Compute(kind, t * rate, i, ledCount, offset, _speed);
                    frame[z] = colors;
                }
                backend.SetAllZoneColors(target.Device.Index, 1 /* Direct: raw color frames */, frame);
            }
        }
        catch (Exception ex)
        {
            // A timer callback must never take the process down: log and stop cleanly.
            BackendLog.Error("EffectEngine.Tick failed — effects stopped", ex);
            Stop();
        }
    }

    /// <summary>Pure function: color of one LED at time t. h in degrees, s/v in [0,1].</summary>
    private static Rgb Compute(EffectKind kind, double t, int i, int ledCount, int offset, double speed)
    {
        double hueAt(int j) => (j * 360.0 / Math.Max(1, ledCount) + offset * 12) % 360;

        switch (kind)
        {
            case EffectKind.Rainbow:
                return Rgb.FromHsv(hueAt(i) + t * 90, 0.9, 1.0);

            case EffectKind.RainbowWave:
                return Rgb.FromHsv(hueAt(i) + 70 * Math.Sin(t * 1.4 + i * 0.45), 0.9, 1.0);

            case EffectKind.ColorCycle:
                return Rgb.FromHsv(t * 70, 0.85, 1.0);

            case EffectKind.Breathing:
            {
                double pulse = (Math.Sin(t * 1.6) + 1) / 2; // 0..1
                double v = 0.12 + 0.88 * pulse * pulse;
                return Rgb.FromHsv(t * 30, 0.75, v);
            }

            case EffectKind.SpectrumSweep:
            {
                double wave = (Math.Sin((i - t * 8) * 0.55) + 1) / 2;
                return Rgb.FromHsv(hueAt(i) - t * 120, 0.9, 0.35 + 0.65 * wave);
            }

            case EffectKind.Twinkle:
            {
                int seed = (i * 73856093) ^ ((int)(t * 3) * 19349663);
                seed = (seed ^ (seed >> 13)) * 1274126177;
                double r = ((seed ^ (seed >> 16)) & 0xFFFFFF) / (double)0xFFFFFF;
                if (r < 0.12 + speed * 0.15)
                    return Rgb.FromHsv(r * 360, 0.15, 1.0); // white sparkle
                return Rgb.FromHsv(hueAt(i), 0.6, 0.08);      // dim base
            }

            case EffectKind.Marquee:
            {
                int head = (int)(t * (6 + speed * 18)) % Math.Max(1, ledCount);
                int dist = (i - head + ledCount) % ledCount;
                if (dist < 3)
                    return Rgb.FromHsv(dist * 40 + t * 60, 0.9, 1.0);
                if (dist < 6)
                    return Rgb.FromHsv(200, 0.8, 0.55);
                return Rgb.FromHsv(220, 0.85, 0.12);
            }

            default:
                return Rgb.FromHsv(0, 0, 1);
        }
    }

    public void Dispose()
    {
        _timer?.Dispose();
    }
}