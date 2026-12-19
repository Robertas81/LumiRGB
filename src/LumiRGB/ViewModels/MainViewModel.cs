using CommunityToolkit.Mvvm.ComponentModel;
using LumiRGB.Core;
using LumiRGB.Services;
using LumiRGB.Views;

namespace LumiRGB.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly BackendManager _manager;
    private readonly EffectEngine _engine;
    private readonly SettingsService _settings;

    [ObservableProperty] private int _selectedNavIndex;
    [ObservableProperty] private string _statusText = "Connecting to RGB devices…";
    [ObservableProperty] private bool _isDemo;

    public LightsViewModel Lights { get; }
    public SettingsViewModel Settings { get; }

    public MainViewModel(BackendManager manager, EffectEngine engine, SettingsService settings)
    {
        _manager = manager;
        _engine = engine;
        _settings = settings;

        Lights = new LightsViewModel(manager, engine, settings);
        Settings = new SettingsViewModel(manager, settings)
        {
            ReconnectRequested = ReconnectCoreAsync
        };

        _lightsPage = new LightsPage { DataContext = Lights };
        _settingsPage = new SettingsPage { DataContext = Settings };

        _engine.StateChanged += () => Lights.OnEngineStateChanged();
        _manager.StatusChanged += UpdateStatus;
        _manager.StatusProgress += OnBackendProgress;
    }

    private void OnBackendProgress(string message)
    {
        var app = System.Windows.Application.Current;
        if (app == null || app.Dispatcher.CheckAccess())
            StatusText = message;
        else
            app.Dispatcher.BeginInvoke(() => StatusText = message);
    }

    private readonly LightsPage _lightsPage;
    private readonly SettingsPage _settingsPage;

    public object SelectedPage => SelectedNavIndex switch
    {
        1 => _settingsPage,
        _ => _lightsPage
    };

    partial void OnSelectedNavIndexChanged(int value) => OnPropertyChanged(nameof(SelectedPage));

    public async Task InitializeBackendAsync() => await ReconnectCoreAsync();

    private async Task ReconnectCoreAsync()
    {
        StatusText = "Connecting to RGB devices…";
        await _manager.ConnectAsync();
        UpdateStatus();

        Lights.OnBackendReady();
        Settings.OnBackendReady();

        if (_settings.RestoreLastEffect && _settings.LastEffect is { } kind)
            Lights.ApplyRestored(kind, _settings.LastEffectSpeed);
    }

    private void UpdateStatus()
    {
        var backend = _manager.Current;
        if (backend == null)
        {
            StatusText = "Connecting…";
            return;
        }

        int count = 0;
        try { count = backend.GetDevices().Count; } catch { /* ignore */ }

        IsDemo = backend.IsDemo;
        StatusText = backend.IsDemo
            ? $"Demo mode — {count} simulated devices. Connect real hardware to light it up."
            : $"Connected via {backend.BackendName} — {count} device(s)";
    }
}