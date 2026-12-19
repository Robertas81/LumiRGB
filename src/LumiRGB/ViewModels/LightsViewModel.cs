using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LumiRGB.Core;
using LumiRGB.Models;
using LumiRGB.Services;

namespace LumiRGB.ViewModels;

/// <summary>The mutually exclusive lighting modes offered on the Lights page.</summary>
public enum LightMode
{
    Off,
    Static,
    Effects
}

public sealed record ModeOption(LightMode Value, string Name, string Description);

public sealed record EffectInfo(EffectKind Kind, string Name, string Description, Brush Preview);

/// <summary>
/// Single "Lights" control surface. The user picks exactly one mode — Off, a Static color,
/// or an animated Effect — and it is applied to every connected device. Switching modes is
/// exclusive: entering Static stops any running effect and pushes the chosen color; entering
/// Effects hands control to the animation engine; Off stops the engine and blanks the LEDs.
/// </summary>
public partial class LightsViewModel : ObservableObject
{
    /// <summary>Mode index passed to the backends. 1 = "Direct" (raw per-LED frames) on the
    /// GPU and ignored by the motherboard backend, so a single value drives both.</summary>
    private const int DirectModeIndex = 1;

    private readonly BackendManager _manager;
    private readonly EffectEngine _engine;
    private readonly SettingsService _settings;
    private bool _loading;
    private bool _syncingMode;
    private bool _syncingColor;

    public ObservableCollection<ModeOption> Modes { get; } = new();
    public ObservableCollection<DeviceInfo> Devices { get; } = new();
    public ObservableCollection<EffectInfo> Effects { get; } = new();

    public IReadOnlyList<Color> PresetColors { get; } = new[]
    {
        Colors.White,
        Color.FromRgb(0xFF, 0x3B, 0x3B),
        Color.FromRgb(0xFF, 0x9F, 0x43),
        Color.FromRgb(0xFF, 0xD6, 0x00),
        Color.FromRgb(0x3B, 0xD6, 0x6C),
        Color.FromRgb(0x3B, 0xC8, 0xD6),
        Color.FromRgb(0x4C, 0x8A, 0xFF),
        Color.FromRgb(0xA5, 0x6C, 0xFF),
        Color.FromRgb(0xFF, 0x6C, 0xD6),
    };

    public Brush HueBrush { get; } = BuildRainbowBrush();

    [ObservableProperty] private LightMode _mode = LightMode.Static;
    [ObservableProperty] private ModeOption? _selectedMode;
    [ObservableProperty] private EffectInfo? _selectedEffect;
    [ObservableProperty] private Color _pickerColor = Colors.Red;
    [ObservableProperty] private double _hueValue;
    [ObservableProperty] private double _satValue = 100;
    [ObservableProperty] private double _valValue = 100;
    [ObservableProperty] private string _hexText = "#FF0000";
    [ObservableProperty] private double _brightness = 100;
    [ObservableProperty] private double _speed = 50;
    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _statusText = "Pick an effect and it runs on every device.";

    public LightsViewModel(BackendManager manager, EffectEngine engine, SettingsService settings)
    {
        _manager = manager;
        _engine = engine;
        _settings = settings;

        Modes.Add(new ModeOption(LightMode.Off, "Off", "Turn every light off."));
        Modes.Add(new ModeOption(LightMode.Static, "Static color", "One solid color across every device."));
        Modes.Add(new ModeOption(LightMode.Effects, "Effects", "Animated patterns across every device."));

        BuildEffectGallery();

        // Select the default mode without firing ApplyMode during construction.
        _loading = true;
        SelectedMode = Modes.First(m => m.Value == LightMode.Static);
        _loading = false;
    }

    // ------------------------------------------------------------------ mode

    public bool IsOffMode => Mode == LightMode.Off;
    public bool IsStaticMode => Mode == LightMode.Static;
    public bool IsEffectsMode => Mode == LightMode.Effects;

    partial void OnSelectedModeChanged(ModeOption? value)
    {
        if (_loading || value == null || value.Value == Mode) return;
        _syncingMode = true;
        Mode = value.Value;
        _syncingMode = false;
    }

    partial void OnModeChanged(LightMode value)
    {
        if (!_syncingMode && SelectedMode?.Value != value)
        {
            _syncingMode = true;
            SelectedMode = Modes.FirstOrDefault(m => m.Value == value);
            _syncingMode = false;
        }

        OnPropertyChanged(nameof(IsOffMode));
        OnPropertyChanged(nameof(IsStaticMode));
        OnPropertyChanged(nameof(IsEffectsMode));

        ApplyMode(value);
    }

    private void ApplyMode(LightMode mode)
    {
        switch (mode)
        {
            case LightMode.Off:
                _engine.Stop();
                ApplyColorToAllDevices(new Rgb(0, 0, 0));
                break;

            case LightMode.Static:
                _engine.Stop();
                ApplyColorToAllDevices(Rgb.FromColor(PickerColor));
                break;

            case LightMode.Effects:
                if (SelectedEffect != null)
                    StartSelectedEffect();
                break;
        }
    }

    private void StartSelectedEffect()
    {
        if (SelectedEffect == null) return;
        _engine.Start(SelectedEffect.Kind, Speed / 100.0);
        _settings.LastEffect = SelectedEffect.Kind;
        _settings.LastEffectSpeed = Speed;
        _settings.Save();
        OnEngineStateChanged();
    }

    // ------------------------------------------------------------------ static color

    partial void OnPickerColorChanged(Color value)
    {
        if (_loading || _syncingColor) return;
        _syncingColor = true;
        try
        {
            var (h, s, v) = ColorUtil.ToHsv(value);
            HueValue = h;
            SatValue = s * 100;
            ValValue = v * 100;
            HexText = ToHex(value);
        }
        finally { _syncingColor = false; }

        if (Mode == LightMode.Static)
            ApplyColorToAllDevices(Rgb.FromColor(value));
    }

    partial void OnHueValueChanged(double value)
    {
        if (_loading) return;
        SyncFromSliders();
    }

    partial void OnSatValueChanged(double value)
    {
        if (_loading) return;
        SyncFromSliders();
    }

    partial void OnValValueChanged(double value)
    {
        if (_loading) return;
        SyncFromSliders();
    }

    private void SyncFromSliders()
    {
        if (_syncingColor) return;
        _syncingColor = true;
        try
        {
            var color = ColorUtil.FromHsv(HueValue, SatValue / 100.0, ValValue / 100.0);
            PickerColor = color;   // OnPickerColorChanged re-entry is blocked by _syncingColor
            HexText = ToHex(color);
        }
        finally { _syncingColor = false; }

        if (Mode == LightMode.Static)
            ApplyColorToAllDevices(Rgb.FromColor(PickerColor));
    }

    [RelayCommand]
    private void SetPreset(Color color)
    {
        if (_loading) return;
        PickerColor = color;
    }

    [RelayCommand]
    private void SetHex()
    {
        if (_loading) return;
        string t = (HexText ?? "").Trim().TrimStart('#');
        if (t.Length == 6)
        {
            try
            {
                byte r = Convert.ToByte(t.Substring(0, 2), 16);
                byte g = Convert.ToByte(t.Substring(2, 2), 16);
                byte b = Convert.ToByte(t.Substring(4, 2), 16);
                PickerColor = Color.FromRgb(r, g, b);
            }
            catch { /* invalid hex — ignore */ }
        }
    }

    private static string ToHex(Color c) => $"#{c.R:X2}{c.G:X2}{c.B:X2}";

    partial void OnBrightnessChanged(double value)
    {
        if (_loading) return;
        var backend = _manager.Current;
        if (backend == null) return;
        foreach (var device in backend.GetDevices())
            backend.SetBrightness(device.Index, (int)value);
    }

    // ------------------------------------------------------------------ effects

    partial void OnSelectedEffectChanged(EffectInfo? value)
    {
        if (_loading || value == null) return;
        if (Mode == LightMode.Effects)
            StartSelectedEffect();
    }

    partial void OnSpeedChanged(double value)
    {
        _engine.UpdateSpeed(value / 100.0);
    }

    public void OnEngineStateChanged()
    {
        IsRunning = _engine.IsRunning;
        if (IsRunning && _engine.ActiveKind is { } kind)
        {
            var info = Effects.FirstOrDefault(e => e.Kind == kind);
            StatusText = info != null
                ? $"\"{info.Name}\" is running on every device."
                : "Effect running.";
        }
        else
        {
            StatusText = "Pick an effect and it runs on every device.";
        }
    }

    private void BuildEffectGallery()
    {
        Effects.Add(new EffectInfo(EffectKind.Rainbow, "Rainbow",
            "Classic smooth rainbow flowing across all LEDs.", RainbowBrush(false)));
        Effects.Add(new EffectInfo(EffectKind.RainbowWave, "Rainbow Wave",
            "Rainbow that ripples like a wave.", RainbowBrush(true)));
        Effects.Add(new EffectInfo(EffectKind.ColorCycle, "Color Cycle",
            "Every LED slowly cycles through the color wheel.", CycleBrush()));
        Effects.Add(new EffectInfo(EffectKind.Breathing, "Breathing",
            "A soft pulsing glow.",
            new LinearGradientBrush(Color.FromRgb(0x0A, 0x1A, 0x33), Color.FromRgb(0x59, 0xC8, 0xE6), 0)));
        Effects.Add(new EffectInfo(EffectKind.SpectrumSweep, "Spectrum Sweep",
            "A bright band of color sweeps across the LEDs.",
            new LinearGradientBrush(Color.FromRgb(0x10, 0x14, 0x1E), Color.FromRgb(0x3B, 0xD6, 0x6C), 0)));
        Effects.Add(new EffectInfo(EffectKind.Twinkle, "Twinkle",
            "Random sparkles over a dim background.",
            new LinearGradientBrush(Color.FromRgb(0x0B, 0x0E, 0x16), Color.FromRgb(0x14, 0x1A, 0x2A), 0)));
        Effects.Add(new EffectInfo(EffectKind.Marquee, "Marquee",
            "A chasing highlight runs around the strip.",
            new LinearGradientBrush(Color.FromRgb(0x10, 0x16, 0x2A), Color.FromRgb(0x4C, 0x8A, 0xFF), 0)));
    }

    private static Brush RainbowBrush(bool diagonal)
    {
        var brush = new LinearGradientBrush();
        brush.StartPoint = diagonal ? new Point(0, 1) : new Point(0, 0.5);
        brush.EndPoint = diagonal ? new Point(1, 0) : new Point(1, 0.5);
        var hues = new[] { 0, 60, 120, 180, 240, 300, 360 };
        for (int i = 0; i < hues.Length; i++)
            brush.GradientStops.Add(new GradientStop(ColorUtil.FromHsv(hues[i], 0.9, 0.95), i / 6.0));
        return brush;
    }

    private static Brush CycleBrush()
    {
        var brush = new LinearGradientBrush();
        brush.StartPoint = new Point(0, 0);
        brush.EndPoint = new Point(1, 0);
        var hues = new[] { 220, 260, 300, 340, 20, 60, 120, 180 };
        for (int i = 0; i < hues.Length; i++)
            brush.GradientStops.Add(new GradientStop(ColorUtil.FromHsv(hues[i], 0.85, 0.95), i / 7.0));
        return brush;
    }

    private static Brush BuildRainbowBrush()
    {
        var brush = new LinearGradientBrush();
        brush.StartPoint = new Point(0, 0.5);
        brush.EndPoint = new Point(1, 0.5);
        var hues = new[] { 0, 60, 120, 180, 240, 300, 360 };
        for (int i = 0; i < hues.Length; i++)
            brush.GradientStops.Add(new GradientStop(ColorUtil.FromHsv(hues[i], 0.9, 1), i / 6.0));
        brush.Freeze();
        return brush;
    }

    // ------------------------------------------------------------------ devices (informational)

    public void OnBackendReady() => LoadDevices();

    [RelayCommand]
    private void Refresh() => LoadDevices();

    private void LoadDevices()
    {
        var backend = _manager.Current;
        if (backend == null) return;
        Devices.Clear();
        foreach (var d in backend.GetDevices())
            Devices.Add(d);
    }

    /// <summary>Push one solid color to every zone of every device (Direct mode).</summary>
    private void ApplyColorToAllDevices(Rgb color)
    {
        var backend = _manager.Current;
        if (backend == null) return;

        foreach (var device in backend.GetDevices())
        {
            var controller = backend.GetController(device.Index);
            if (controller == null) continue;

            var zoneColors = controller.Zones
                .Select(z => Enumerable.Repeat(color, z.LedCount).ToArray())
                .ToArray();
            backend.SetAllZoneColors(device.Index, DirectModeIndex, zoneColors);
        }
    }

    /// <summary>Restore the last-used effect: switch to Effects mode and run it.</summary>
    public void ApplyRestored(EffectKind kind, double speed)
    {
        _loading = true;
        SelectedEffect = Effects.FirstOrDefault(e => e.Kind == kind);
        Speed = speed;
        _loading = false;

        SelectedMode = Modes.First(m => m.Value == LightMode.Effects); // triggers ApplyMode -> start
    }
}