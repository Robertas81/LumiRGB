using System.IO;
using System.Text.Json;
using LumiRGB.Models;

namespace LumiRGB.Services;

public class AppSettings
{
    public bool LaunchAtStartup { get; set; }
    public bool ForceDemoMode { get; set; }
    public EffectKind? LastEffect { get; set; }
    public double LastEffectSpeed { get; set; } = 50;
    public bool RestoreLastEffect { get; set; } = true;
}

public sealed class SettingsService
{
    private static readonly string SettingsPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        "LumiRGB", "settings.json");

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public bool LaunchAtStartup { get; set; }
    public bool ForceDemoMode { get; set; }
    public EffectKind? LastEffect { get; set; }
    public double LastEffectSpeed { get; set; } = 50;
    public bool RestoreLastEffect { get; set; } = true;

    public static SettingsService Load()
    {
        try
        {
            if (File.Exists(SettingsPath))
            {
                var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsPath));
                if (s != null)
                    return new SettingsService
                    {
                        LaunchAtStartup = s.LaunchAtStartup,
                        ForceDemoMode = s.ForceDemoMode,
                        LastEffect = s.LastEffect,
                        LastEffectSpeed = s.LastEffectSpeed,
                        RestoreLastEffect = s.RestoreLastEffect
                    };
            }
        }
        catch { /* corrupt settings -> defaults */ }
        return new SettingsService();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(SettingsPath)!);
            File.WriteAllText(SettingsPath, JsonSerializer.Serialize(new AppSettings
            {
                LaunchAtStartup = LaunchAtStartup,
                ForceDemoMode = ForceDemoMode,
                LastEffect = LastEffect,
                LastEffectSpeed = LastEffectSpeed,
                RestoreLastEffect = RestoreLastEffect
            }, Options));
        }
        catch { /* non-fatal */ }
    }
}