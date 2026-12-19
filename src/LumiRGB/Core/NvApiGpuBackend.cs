using System.Diagnostics;
using LumiRGB.Core.NvApi;
using LumiRGB.Models;

namespace LumiRGB.Core;

/// <summary>
/// Independent native backend for Gigabyte RTX 50-series GPUs: talks straight to the
/// card's RGB Fusion 2 controller over NVIDIA's NVAPI I2C path (user-mode, ships with the
/// graphics driver — no OpenRGB process, no kernel driver). Ported from OpenRGB's
/// GigabyteRGBFusion2BlackwellGPU driver.
/// </summary>
public sealed class NvApiGpuBackend : IRgbBackend
{
    private sealed class GpuDevice
    {
        public required IntPtr Handle;
        public required GpuModel Model;
        public required GpuZone[] Zones;
        public required GpuMode[] Modes;
        public int ActiveMode;                       // index into Modes
        public int Brightness = 100;                 // UI scale 0..100
        public int Speed = 50;                       // UI scale 0..100
        public Rgb[][] ZoneColors = Array.Empty<Rgb[]>();
        public long LastFrameStamp;                  // monotonic timestamp, throttles 0x12 writes
    }

    private readonly List<GpuDevice> _devices = new();
    private readonly object _stateLock = new();

    /// <summary>
    /// Paced writer: state setters only mark devices dirty and signal this queue; the writer
    /// thread coalesces bursts into single frames so the slow I2C bus never sees more than
    /// one frame per pacing window (latest-wins). Without this, software effects streaming
    /// 30 fps × per-zone calls overflow the controller and the LEDs flicker.
    /// </summary>
    private readonly HashSet<int> _dirtyDevices = new();
    private readonly object _queueLock = new();
    private Thread? _writerThread;
    private volatile bool _writerRunning;

    /// <summary>The controller's mode register (0x12) accepts at most ~9 writes/second.</summary>
    private const int ModeRegisterThrottleMs = 110;

    /// <summary>Minimum gap between Direct (0x16) frames — keeps the bus at ≤ ~40 fps.</summary>
    private const int DirectFrameThrottleMs = 25;

    public string BackendName => "NVAPI native";
    public bool IsDemo => false;

    public event Action<string>? Progress;

    /// <summary>
    /// Initializes NVAPI and enumerates supported Gigabyte GPUs. Synchronous and fast
    /// (single-digit milliseconds); callers should invoke it from a background thread.
    /// </summary>
    public bool Connect()
    {
        try
        {
            Progress?.Invoke("Initializing NVAPI…");
            if (!NvApiNative.Initialize())
            {
                Progress?.Invoke("nvapi64.dll not available — install/update the NVIDIA graphics driver.");
                return false;
            }

            var handles = NvApiNative.EnumerateGpus();
            if (handles == null)
            {
                Progress?.Invoke("NVAPI reported no GPUs.");
                BackendLog.Warn("NVAPI enumerated zero GPUs.");
                return false;
            }

            BackendLog.Info($"NVAPI initialized; {handles.Length} physical GPU(s) enumerated.");
            Progress?.Invoke($"Found {handles.Length} GPU(s), matching Gigabyte RGB Fusion 2 models…");

            var found = new List<GpuDevice>();
            foreach (var handle in handles)
            {
                var ids = NvApiNative.GetPciIdentifiers(handle);
                if (ids == null) continue;

                // NVAPI packs pairs into one 32-bit value:
                //   device_id     = (pciDevice << 16) | pciVendor
                //   subSystemId   = (subSystemDevice << 16) | subSystemVendor
                uint pciVendor = ids.Value.DeviceId & 0xFFFF;
                uint pciDevice = ids.Value.DeviceId >> 16;
                uint subVendor = ids.Value.SubSystemId & 0xFFFF;
                uint subDevice = ids.Value.SubSystemId >> 16;

                if (pciVendor != GigabyteBlackwellGpu.NvidiaVendorId ||
                    subVendor != GigabyteBlackwellGpu.GigabyteSubsystemVendor)
                    continue;

                var model = GigabyteBlackwellGpu.Match(pciDevice, subDevice);
                if (model == null)
                {
                    BackendLog.Info($"GPU {pciDevice:X4}:{subDevice:X4} not in supported model table.");
                    Progress?.Invoke($"GPU {pciDevice:X4}:{subDevice:X4} is not a supported Gigabyte RTX 50-series model.");
                    continue;
                }

                BackendLog.Info($"Matched {model.Name} (PCI {pciDevice:X4}:{subDevice:X4}, layout {model.Layout}).");

                var zones = GigabyteBlackwellGpu.GetZones(model.Layout);
                found.Add(new GpuDevice
                {
                    Handle = handle,
                    Model = model,
                    Zones = zones,
                    Modes = GigabyteBlackwellGpu.GetModes(model.Layout),
                    ZoneColors = zones.Select(z => Enumerable.Repeat(new Rgb(255, 255, 255), z.LedCount).ToArray()).ToArray(),
                });

                Progress?.Invoke($"Detected {model.Name}.");
            }

            if (found.Count == 0)
            {
                Progress?.Invoke("No supported Gigabyte GPU found.");
                return false;
            }

            _devices.AddRange(found);

            // Best-effort liveness probe: OpenRGB's 0x10 handshake to each controller. It
            // confirms the IT5701 answers on the bus (logged as "controller responded ...")
            // and can wake a display engine left latched. Never blocks startup: a failed
            // probe is logged and the writer keeps retrying on every later change.
            for (int i = 0; i < _devices.Count; i++)
            {
                var probe = ControllerHealthCheck(i);
                if (probe == null)
                    BackendLog.Warn($"Controller liveness probe got no response for device {i} — if the LEDs stay dark, power-cycle the PC.");
            }

            StartWriter();
            BackendLog.Info($"Native backend ready with {_devices.Count} device(s).");
            Progress?.Invoke($"Native backend ready: {_devices.Count} device(s).");
            return true;
        }
        catch (Exception ex)
        {
            BackendLog.Error("NvApiGpuBackend.Connect failed", ex);
            Progress?.Invoke($"NVAPI backend error: {ex.Message}");
            return false;
        }
    }

    public IReadOnlyList<DeviceInfo> GetDevices()
    {
        lock (_stateLock)
        {
            return _devices.Select((d, i) => new DeviceInfo(
                Index: i,
                Name: d.Model.Name,
                Vendor: "Gigabyte",
                Kind: DeviceKind.Gpu,
                Description: "Gigabyte RGB Fusion 2 GPU (native NVAPI)",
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
                Device = GetDevices()[deviceIndex],
                Zones = d.Zones.Select((z, i) => new ZoneInfo(i, z.Name, z.LedCount)).ToArray(),
                Modes = d.Modes.Select((m, i) => new ModeInfo(i, m.Name)).ToArray(),
                CurrentMode = d.ActiveMode,
                Brightness = d.Brightness,
                ZoneColors = d.ZoneColors
                    .Select((colors, i) => (i, colors))
                    .ToDictionary(k => k.Item1, v => v.Item2),
            };
        }
    }

    /// <summary>
    /// Applies <paramref name="colors"/> to one zone (and adopts <paramref name="modeIndex"/>
    /// as the active mode, matching OpenRGB's DeviceUpdateZoneLEDs behavior of refreshing
    /// the whole frame), then pushes a full frame to the card.
    /// </summary>
    public void SetZoneColors(int deviceIndex, int zoneIndex, int modeIndex, IReadOnlyList<Rgb> colors)
    {
        GpuDevice? device = null;
        lock (_stateLock)
        {
            if (deviceIndex < 0 || deviceIndex >= _devices.Count) return;
            device = _devices[deviceIndex];

            if (modeIndex >= 0 && modeIndex < device.Modes.Length)
                device.ActiveMode = modeIndex;

            if (zoneIndex >= 0 && zoneIndex < device.Zones.Length && colors.Count > 0)
            {
                int ledCount = device.Zones[zoneIndex].LedCount;
                var stored = new Rgb[ledCount];
                for (int i = 0; i < ledCount; i++)
                    stored[i] = i < colors.Count ? colors[i] : colors[^1];
                if (zoneIndex < device.ZoneColors.Length)
                    device.ZoneColors[zoneIndex] = stored;
            }
        }

        if (device != null) MarkDirty(deviceIndex);
    }

    public void SetAllZoneColors(int deviceIndex, int modeIndex, IReadOnlyList<Rgb[]> zoneColors)
    {
        GpuDevice? device = null;
        lock (_stateLock)
        {
            if (deviceIndex < 0 || deviceIndex >= _devices.Count) return;
            device = _devices[deviceIndex];

            if (modeIndex >= 0 && modeIndex < device.Modes.Length)
                device.ActiveMode = modeIndex;

            for (int z = 0; z < device.Zones.Length && z < zoneColors.Count; z++)
            {
                var src = zoneColors[z];
                if (src.Length == 0) continue;
                int ledCount = device.Zones[z].LedCount;
                var stored = new Rgb[ledCount];
                for (int i = 0; i < ledCount; i++)
                    stored[i] = i < src.Length ? src[i] : src[^1];
                if (z < device.ZoneColors.Length)
                    device.ZoneColors[z] = stored;
            }
        }

        if (device != null) MarkDirty(deviceIndex);
    }

    public void SetMode(int deviceIndex, int modeIndex)
    {
        GpuDevice? device = null;
        lock (_stateLock)
        {
            if (deviceIndex < 0 || deviceIndex >= _devices.Count) return;
            device = _devices[deviceIndex];
            if (modeIndex >= 0 && modeIndex < device.Modes.Length)
                device.ActiveMode = modeIndex;
        }
        if (device != null) MarkDirty(deviceIndex);
    }

    public void SetBrightness(int deviceIndex, int brightness)
    {
        GpuDevice? device = null;
        lock (_stateLock)
        {
            if (deviceIndex < 0 || deviceIndex >= _devices.Count) return;
            device = _devices[deviceIndex];
            device.Brightness = Math.Clamp(brightness, 0, 100);
        }
        if (device != null) MarkDirty(deviceIndex);
    }

    public bool SetModeSpeed(int deviceIndex, int speed)
    {
        GpuDevice? device = null;
        lock (_stateLock)
        {
            if (deviceIndex < 0 || deviceIndex >= _devices.Count) return false;
            device = _devices[deviceIndex];
            var mode = device.Modes[device.ActiveMode];
            if (!mode.HasSpeed) return false;
            device.Speed = Math.Clamp(speed, 0, 100);
        }
        if (device != null) MarkDirty(deviceIndex);
        return true;
    }

    /// <summary>Writes the current configuration to the card's firmware (survives reboot).</summary>
    public void SaveToHardware(int deviceIndex)
    {
        lock (_stateLock)
        {
            if (deviceIndex < 0 || deviceIndex >= _devices.Count) return;
            var d = _devices[deviceIndex];
            NvApiNative.I2cWrite(d.Handle, GigabyteBlackwellGpu.I2cDeviceAddress,
                GigabyteBlackwellGpu.BuildSaveConfigPacket());
        }
    }

    // ---------------- paced writer ----------------

    private void MarkDirty(int deviceIndex)
    {
        lock (_queueLock)
        {
            _dirtyDevices.Add(deviceIndex);
            Monitor.PulseAll(_queueLock);
        }
    }

    private void StartWriter()
    {
        if (_writerThread != null) return;
        _writerRunning = true;
        _writerThread = new Thread(WriterLoop)
        {
            IsBackground = true,
            Name = "LumiRGB NVAPI I2C writer",
        };
        _writerThread.Start();
    }

    private void WriterLoop()
    {
        while (_writerRunning)
        {
            GpuDevice[] due;
            lock (_queueLock)
            {
                while (_dirtyDevices.Count == 0 && _writerRunning)
                    Monitor.Wait(_queueLock);
                if (!_writerRunning) return;

                due = new GpuDevice[_dirtyDevices.Count];
                int n = 0;
                foreach (int idx in _dirtyDevices)
                {
                    if (idx >= 0 && idx < _devices.Count) due[n++] = _devices[idx];
                }
                Array.Resize(ref due, n);
                _dirtyDevices.Clear();
            }

            foreach (var device in due)
            {
                // Pace Direct-mode frames so effect bursts never exceed the I2C bus budget.
                // Non-Direct frames keep their stricter 0x12 throttle inside SendFullFrame.
                bool isDirect;
                long last;
                lock (_stateLock)
                {
                    var mode = device.Modes[device.ActiveMode];
                    isDirect = mode.Value == GigabyteBlackwellGpu.ModeDirect;
                    last = device.LastFrameStamp;
                }

                if (isDirect && last != 0)
                {
                    double elapsedMs = (Stopwatch.GetTimestamp() - last) * 1000.0 / Stopwatch.Frequency;
                    if (elapsedMs < DirectFrameThrottleMs)
                        Thread.Sleep((int)(DirectFrameThrottleMs - elapsedMs));
                }

                SendFullFrame(device);
            }
        }
    }

    // ---------------- frame transmission ----------------

    private void SendFullFrame(GpuDevice device)
    {
        GpuMode mode;
        byte speedByte;
        byte brightnessByte;
        Rgb[][] zoneColors;

        lock (_stateLock)
        {
            mode = device.Modes[device.ActiveMode];
            speedByte = GigabyteBlackwellGpu.MapSpeed(device.Speed);
            brightnessByte = GigabyteBlackwellGpu.MapBrightness(device.Brightness);
            zoneColors = device.ZoneColors;
        }

        // The mode register (0x12) is throttled by the controller firmware to ~9 writes/s;
        // the color register (0x16, "Direct") is unrestricted. OpenRGB uses Direct for
        // software effects for exactly this reason.
        bool isDirect = mode.Value == GigabyteBlackwellGpu.ModeDirect;
        if (!isDirect)
        {
            long now = Stopwatch.GetTimestamp();
            long lastMs = device.LastFrameStamp;
            if (lastMs != 0)
            {
                double elapsedMs = (now - lastMs) * 1000.0 / Stopwatch.Frequency;
                if (elapsedMs < ModeRegisterThrottleMs)
                    Thread.Sleep((int)(ModeRegisterThrottleMs - elapsedMs));
            }
        }

        int hwZones = GigabyteBlackwellGpu.HardwareZoneCount(device.Model.Layout);
        // Hardware zones with no matching UI zone (Gaming hw4/hw5) get OpenRGB's colors.back()
        // — the LAST zone's color (Side logo) — not the first. Every layout's final zone is
        // single-LED, so [Length-1][0] is exactly colors.back().
        var lastColor = zoneColors.Length > 0 ? zoneColors[zoneColors.Length - 1][0] : new Rgb(255, 255, 255);

        for (int hw = 0; hw < hwZones; hw++)
        {
            // AORUS Waterforce: hardware zone 0 does not exist on the card.
            if (device.Model.Layout == GpuLayout.AorusWaterforce && hw == 0) continue;

            int ui = GigabyteBlackwellGpu.UiZoneForHardware(device.Model.Layout, hw);

            Rgb[] zoneLedColors = ui >= 0 && ui < zoneColors.Length ? zoneColors[ui] : new[] { lastColor };
            Rgb zoneColor = zoneLedColors[0];

            // Per-LED payload only when the zone's LEDs differ and the mode honors colors.
            Rgb[]? payload = null;
            if (mode.ColorMode == FusionColorMode.PerLed && !zoneLedColors.All(c => c == zoneLedColors[0]))
                payload = zoneLedColors;

            var pkt = GigabyteBlackwellGpu.BuildZonePacket(
                mode.Value, speedByte, brightnessByte, zoneColor, hw, payload, device.Model.Layout);

            int status = NvApiNative.I2cWrite(device.Handle, GigabyteBlackwellGpu.I2cDeviceAddress, pkt);
            if (status != NvApiNative.NvApiOk)
            {
                BackendLog.Warn($"I2C write failed: status=0x{status:X8} zone={hw} mode={mode.Value}");
            }
        }

        // Record throttle timestamp (monotonic).
        device.LastFrameStamp = Stopwatch.GetTimestamp();
    }

    /// <summary>
    /// Diagnostic: writes one distinct solid color to each hardware zone (paced), so a human
    /// can identify which physical LED each hardware zone index actually drives. OpenRGB's
    /// zone table may not match the card's real wiring (see OpenRGB issue #5197 for the
    /// RTX 5070 Gaming OC); this reveals the truth on the actual hardware.
    /// </summary>
    public void ProbeHardwareZones(int deviceIndex, Rgb[] zoneColors, int paceMs)
    {
        if (deviceIndex < 0 || deviceIndex >= _devices.Count) return;
        var device = _devices[deviceIndex];
        int hwZones = Math.Min(GigabyteBlackwellGpu.HardwareZoneCount(device.Model.Layout), zoneColors.Length);

        for (int hw = 0; hw < hwZones; hw++)
        {
            var c = zoneColors[hw];
            var pkt = GigabyteBlackwellGpu.BuildZonePacket(
                GigabyteBlackwellGpu.ModeStatic,
                GigabyteBlackwellGpu.SpeedNormal,
                GigabyteBlackwellGpu.BrightnessMax,
                c, hw, null, device.Model.Layout);

            int status = NvApiNative.I2cWrite(device.Handle, GigabyteBlackwellGpu.I2cDeviceAddress, pkt);
            BackendLog.Info($"probe: hwZone {hw} -> ({c.R},{c.G},{c.B}) status=0x{status:X8}");
            Thread.Sleep(paceMs);
        }
    }

    /// <summary>
    /// Diagnostic: performs OpenRGB's controller detection handshake — writes the 0x10 probe
    /// packet and reads 4 bytes back. A live IT5701 answers e.g. "01 01 01 00" (NVIDIA,
    /// gaming layout). Failure or garbage means the controller is not responding on the bus.
    /// </summary>
    public byte[]? ControllerHealthCheck(int deviceIndex)
    {
        if (deviceIndex < 0 || deviceIndex >= _devices.Count) return null;
        var device = _devices[deviceIndex];

        var probe = new byte[64];
        probe[0] = 0x10;
        probe[1] = 0x01;
        int wstatus = NvApiNative.I2cWrite(device.Handle, GigabyteBlackwellGpu.I2cDeviceAddress, probe);
        if (wstatus != NvApiNative.NvApiOk)
        {
            BackendLog.Warn($"health: probe write failed status=0x{wstatus:X8}");
            return null;
        }

        Thread.Sleep(20);
        var buf = new byte[4];
        int rstatus = NvApiNative.I2cRead(device.Handle, GigabyteBlackwellGpu.I2cDeviceAddress, buf);
        if (rstatus != NvApiNative.NvApiOk)
        {
            BackendLog.Warn($"health: read failed status=0x{rstatus:X8}");
            return null;
        }

        BackendLog.Info($"health: controller responded {buf[0]:X2} {buf[1]:X2} {buf[2]:X2} {buf[3]:X2}");
        return buf;
    }

    public void Dispose()
    {
        _writerRunning = false;
        lock (_queueLock) Monitor.PulseAll(_queueLock);
        try { _writerThread?.Join(500); } catch { /* ignore */ }
        _writerThread = null;
        // NVAPI has no per-process teardown we need; handles become invalid on driver unload.
    }
}