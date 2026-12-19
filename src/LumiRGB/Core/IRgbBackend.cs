using LumiRGB.Models;

namespace LumiRGB.Core;

/// <summary>
/// Abstraction over the device-control engine. The production implementation talks to
/// hardware directly (NVAPI for GPUs, USB HID for Gigabyte motherboards); a mock
/// implementation is used for demo mode so the UI can be exercised without hardware.
/// </summary>
public interface IRgbBackend : IDisposable
{
    string BackendName { get; }
    bool IsDemo { get; }

    IReadOnlyList<DeviceInfo> GetDevices();
    ControllerData? GetController(int deviceIndex);

    /// <summary>Send a full frame of colors for one zone (used by software effects).</summary>
    void SetZoneColors(int deviceIndex, int zoneIndex, int modeIndex, IReadOnlyList<Rgb> colors);

    /// <summary>
    /// Apply colors for every zone of a device and push one combined frame. Backends with a
    /// paced writer can coalesce this into a single bus transaction instead of one per zone.
    /// </summary>
    void SetAllZoneColors(int deviceIndex, int modeIndex, IReadOnlyList<Rgb[]> zoneColors)
    {
        for (int z = 0; z < zoneColors.Count; z++)
            SetZoneColors(deviceIndex, z, modeIndex, zoneColors[z]);
    }

    void SetMode(int deviceIndex, int modeIndex);

    /// <summary>Brightness 0..100.</summary>
    void SetBrightness(int deviceIndex, int brightness);

    /// <summary>Mode speed 0..100. Returns false when the device/driver does not support speed control.</summary>
    bool SetModeSpeed(int deviceIndex, int speed);
}