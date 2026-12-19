using LumiRGB.Models;

namespace LumiRGB.Core;

/// <summary>
/// Merges several live backends into a single device list — typically the native NVAPI GPU
/// backend first and the native motherboard HID backend second, so the motherboard's ARGB
/// headers appear alongside the GPU. Synthetic device indices are assigned in
/// merge order and routed back to the owning sub-backend.
/// <para>
/// While more than one engine is active, GPU-class devices reported by any engine after the
/// first are hidden: the native backend owns the graphics card's lighting, and two engines
/// writing the same controller causes visible flicker.
/// </para>
/// </summary>
public sealed class CompositeBackend : IRgbBackend
{
    private readonly List<IRgbBackend> _subBackends;
    private readonly object _gate = new();
    private List<Route> _routes = new();
    private bool _disposed;

    private readonly record struct Route(IRgbBackend Backend, int NativeIndex, DeviceInfo Device);

    /// <param name="subBackends">
    /// Live backends in priority order. The first backend keeps ownership of GPU-class
    /// devices; later backends contribute everything except GPUs.
    /// </param>
    public CompositeBackend(params IRgbBackend[] subBackends)
    {
        _subBackends = new List<IRgbBackend>(subBackends);
        RebuildRoutes();
    }

    public string BackendName => string.Join(" + ", _subBackends.Select(b => b.BackendName));
    public bool IsDemo => false;

    private List<Route> RebuildRoutes()
    {
        var routes = new List<Route>();
        foreach (var sub in _subBackends)
        {
            DeviceInfo[] devices;
            try { devices = sub.GetDevices().ToArray(); }
            catch { continue; } // a sub-backend that died contributes nothing

            foreach (var d in devices)
            {
                // GPU-class devices from any engine after the first are hidden: the native
                // backend already owns the card, and double-writing flickers. If the first
                // engine contributed nothing, the GPU still surfaces from the other engine.
                if (routes.Count > 0 && d.Kind == DeviceKind.Gpu)
                    continue;
                routes.Add(new Route(sub, d.Index, d));
            }
        }

        lock (_gate) _routes = routes;
        return routes;
    }

    public IReadOnlyList<DeviceInfo> GetDevices()
    {
        var routes = RebuildRoutes();
        var devices = new List<DeviceInfo>(routes.Count);
        for (int i = 0; i < routes.Count; i++)
            devices.Add(routes[i].Device with { Index = i });
        return devices;
    }

    private bool TryResolve(int deviceIndex, out Route route)
    {
        lock (_gate)
        {
            if (deviceIndex >= 0 && deviceIndex < _routes.Count)
            {
                route = _routes[deviceIndex];
                return true;
            }
        }
        route = default;
        return false;
    }

    public ControllerData? GetController(int deviceIndex)
        => TryResolve(deviceIndex, out var r) ? r.Backend.GetController(r.NativeIndex) : null;

    public void SetZoneColors(int deviceIndex, int zoneIndex, int modeIndex, IReadOnlyList<Rgb> colors)
    {
        if (TryResolve(deviceIndex, out var r))
            r.Backend.SetZoneColors(r.NativeIndex, zoneIndex, modeIndex, colors);
    }

    public void SetAllZoneColors(int deviceIndex, int modeIndex, IReadOnlyList<Rgb[]> zoneColors)
    {
        if (TryResolve(deviceIndex, out var r))
            r.Backend.SetAllZoneColors(r.NativeIndex, modeIndex, zoneColors);
    }

    public void SetMode(int deviceIndex, int modeIndex)
    {
        if (TryResolve(deviceIndex, out var r))
            r.Backend.SetMode(r.NativeIndex, modeIndex);
    }

    public void SetBrightness(int deviceIndex, int brightness)
    {
        if (TryResolve(deviceIndex, out var r))
            r.Backend.SetBrightness(r.NativeIndex, brightness);
    }

    public bool SetModeSpeed(int deviceIndex, int speed)
        => TryResolve(deviceIndex, out var r) && r.Backend.SetModeSpeed(r.NativeIndex, speed);

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed) return;
            _disposed = true;
        }
        foreach (var sub in _subBackends)
        {
            try { sub.Dispose(); } catch { /* best effort */ }
        }
    }
}