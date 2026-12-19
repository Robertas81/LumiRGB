using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using LumiRGB.Core;
using LumiRGB.Services;
using LumiRGB.ViewModels;

namespace LumiRGB;

public partial class App : Application
{
    protected override async void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // Some virtualized/remote desktop sessions have a broken WPF GPU path that
        // renders a blank white client area. Software rendering is deterministic here.
        RenderOptions.ProcessRenderMode = RenderMode.SoftwareOnly;

        var settings = SettingsService.Load();
        var manager = new BackendManager(settings);
        var engine = new EffectEngine(manager);
        var viewModel = new MainViewModel(manager, engine, settings);

        var window = new MainWindow { DataContext = viewModel };
        MainWindow = window;
        window.Show();
        DwmHelper.ApplyWin11Style(window);

        await viewModel.InitializeBackendAsync();
    }
}