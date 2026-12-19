using System;
using System.Windows;
using System.Windows.Forms;

namespace LumiRGB;

public partial class MainWindow : Window
{
    private NotifyIcon? _trayIcon;

    public MainWindow()
    {
        InitializeComponent();
        StateChanged += OnWindowStateChanged;
        Closed += OnWindowClosed;
    }

    private void OnWindowStateChanged(object? sender, EventArgs e)
    {
        // Minimizing parks the app in the system tray (like Gigabyte's own software):
        // the window leaves the taskbar but the lighting controller keeps running.
        if (WindowState != WindowState.Minimized) return;
        ShowInTaskbar = false;
        Hide();
        ShowTrayIcon();
    }

    private void ShowTrayIcon()
    {
        if (_trayIcon != null) return;

        _trayIcon = new NotifyIcon
        {
            Icon = LoadTrayIcon(),
            Text = "LumiRGB",
            Visible = true,
        };
        _trayIcon.DoubleClick += (_, _) => RestoreFromTray();

        var menu = new ContextMenuStrip();
        menu.Items.Add("Open LumiRGB", null, (_, _) => RestoreFromTray());
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => ExitApp());
        _trayIcon.ContextMenuStrip = menu;
    }

    private static System.Drawing.Icon LoadTrayIcon()
    {
        try
        {
            var uri = new Uri("pack://application:,,,/Assets/LumiRGB.ico");
            var stream = System.Windows.Application.GetResourceStream(uri)?.Stream;
            if (stream != null) return new System.Drawing.Icon(stream);
        }
        catch { /* fall back to the default icon below */ }
        return System.Drawing.SystemIcons.Application;
    }

    private void RestoreFromTray()
    {
        Show();
        ShowInTaskbar = true;
        WindowState = WindowState.Normal;
        Activate();
    }

    private void ExitApp()
    {
        DisposeTrayIcon();
        System.Windows.Application.Current.Shutdown();
    }

    private void OnWindowClosed(object? sender, EventArgs e) => DisposeTrayIcon();

    private void DisposeTrayIcon()
    {
        if (_trayIcon == null) return;
        _trayIcon.Visible = false;
        _trayIcon.Dispose();
        _trayIcon = null;
    }
}