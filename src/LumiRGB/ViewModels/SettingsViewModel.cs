using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using LumiRGB.Core;
using LumiRGB.Services;

namespace LumiRGB.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly BackendManager _manager;
    private readonly SettingsService _settings;

    public Func<Task>? ReconnectRequested { get; set; }

    [ObservableProperty] private bool _launchAtStartup;
    [ObservableProperty] private bool _demoMode;
    [ObservableProperty] private bool _restoreLastEffect;
    [ObservableProperty] private string _backendStatus = "Not connected yet";
    [ObservableProperty] private string _deviceSummary = "";

    public string GccGuide =>
        "To fully replace GIGABYTE Control Center (GCC) Dynamic Lighting:\n\n" +
        "1. Uninstall GCC (Settings → Apps → Installed apps → Gigabyte Control Center), or at minimum disable its RGB modules and startup entries.\n" +
        "2. If lights flicker or ignore commands, check services.msc for leftover \"Gigabyte\"/\"RGB\" services and stop them.\n" +
        "3. Restart LumiRGB — it now drives your Gigabyte GPU and motherboard ARGB headers natively; no other RGB software is needed.";

    public SettingsViewModel(BackendManager manager, SettingsService settings)
    {
        _manager = manager;
        _settings = settings;

        _launchAtStartup = settings.LaunchAtStartup || StartupManager.IsRegistered();
        _demoMode = settings.ForceDemoMode;
        _restoreLastEffect = settings.RestoreLastEffect;
    }

    partial void OnLaunchAtStartupChanged(bool value)
    {
        _settings.LaunchAtStartup = value;
        _settings.Save();
        StartupManager.SetEnabled(value);
    }

    partial void OnRestoreLastEffectChanged(bool value)
    {
        _settings.RestoreLastEffect = value;
        _settings.Save();
    }

    partial void OnDemoModeChanged(bool value)
    {
        _settings.ForceDemoMode = value;
        _settings.Save();
        ReconnectRequested?.Invoke();
    }

    public void OnBackendReady()
    {
        var backend = _manager.Current;
        if (backend == null)
        {
            BackendStatus = "Not connected";
            DeviceSummary = "";
            return;
        }

        int count = 0;
        try { count = backend.GetDevices().Count; } catch { /* ignore */ }

        BackendStatus = backend.IsDemo
            ? "Demo mode — simulated devices. Connect real hardware to control it."
            : $"Connected through {backend.BackendName}.";
        DeviceSummary = $"{count} RGB device(s) detected.";
    }

    [RelayCommand]
    private async Task ReconnectAsync()
    {
        if (ReconnectRequested != null)
            await ReconnectRequested();
    }
}