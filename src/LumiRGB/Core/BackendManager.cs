using LumiRGB.Models;
using LumiRGB.Services;

namespace LumiRGB.Core;

/// <summary>
/// Chooses and owns the active backend. The native NVAPI GPU backend and the native
/// motherboard HID backend are both attempted and merged into a <see cref="CompositeBackend"/>
/// when both succeed, so the GPU and the motherboard show up as separate devices. Falls
/// back to a single engine, then to demo mode (or when the user forces it in settings).
/// </summary>
public sealed class BackendManager
{
    private readonly SettingsService _settings;
    private IRgbBackend? _current;

    public IRgbBackend? Current => _current;
    public bool IsDemo => _current?.IsDemo ?? true;

    public event Action? StatusChanged;

    /// <summary>Live connection progress messages (safe to display directly).</summary>
    public event Action<string>? StatusProgress;

    public BackendManager(SettingsService settings)
    {
        _settings = settings;
    }

    public async Task<IRgbBackend?> ConnectAsync(CancellationToken ct = default)
    {
        DisposeCurrent();

        if (!_settings.ForceDemoMode)
        {
            // 1) Native NVAPI backend — talks straight to Gigabyte RTX 50-series GPUs,
            //    no OpenRGB process involved. Fast and independent.
            NvApiGpuBackend? native = null;
            try
            {
                var n = new NvApiGpuBackend();
                n.Progress += msg => StatusProgress?.Invoke(msg);
                if (await Task.Run(() => n.Connect(), ct)) native = n;
                else n.Dispose();
            }
            catch (Exception ex) { BackendLog.Error("Native NVAPI backend failed", ex); }

            // 2) Native motherboard backend — Gigabyte IT5701/IT5702 over USB HID
            //    (feature reports). Always attempted: it covers the board's ARGB_V2
            //    headers, which the GPU backend cannot see. When both engines are live
            //    they are merged into one device list; the native GPU backend keeps
            //    ownership of the graphics card so nothing is double-written.
            GigabyteHidBackend? board = null;
            try
            {
                StatusProgress?.Invoke(native != null
                    ? "GPU ready — checking the motherboard RGB controller…"
                    : "Native GPU backend unavailable — checking the motherboard…");
                var m = new GigabyteHidBackend();
                m.Progress += msg => StatusProgress?.Invoke(msg);
                if (await Task.Run(() => m.Connect(), ct)) board = m;
                else m.Dispose();
            }
            catch (Exception ex) { BackendLog.Error("Motherboard HID backend failed", ex); }

            if (native != null && board != null)
            {
                _current = new CompositeBackend(native, board);
                StatusChanged?.Invoke();
                return _current;
            }
            if (native != null)
            {
                _current = native;
                StatusChanged?.Invoke();
                return _current;
            }
            if (board != null)
            {
                _current = board;
                StatusChanged?.Invoke();
                return _current;
            }
        }

        _current = new MockBackend();
        StatusChanged?.Invoke();
        return _current;
    }

    public void ForceDemo()
    {
        DisposeCurrent();
        _current = new MockBackend();
        StatusChanged?.Invoke();
    }

    private void DisposeCurrent()
    {
        try { _current?.Dispose(); } catch { /* ignore */ }
        _current = null;
    }
}