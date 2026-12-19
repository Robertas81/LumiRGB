using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace LumiRGB.Services;

/// <summary>Windows 11 window styling: dark title bar and Mica backdrop when supported.</summary>
public static class DwmHelper
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int pvAttribute, int cbAttribute);

    private const int DWMWA_USE_IMMERSIVE_DARK_MODE_OLD = 19;
    private const int DWMWA_USE_IMMERSIVE_DARK_MODE = 20;
    private const int DWMWA_SYSTEMBACKDROP_TYPE = 38; // Win11 22H2+
    private const int DWMSBT_MAINWINDOW = 2;          // Mica

    public static void ApplyWin11Style(Window window)
    {
        var helper = new WindowInteropHelper(window);
        var hwnd = helper.EnsureHandle();

        TrySet(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE, 1);
        TrySet(hwnd, DWMWA_USE_IMMERSIVE_DARK_MODE_OLD, 1);
        // Note: DWMWA_SYSTEMBACKDROP_TYPE (Mica) intentionally not used — it makes the
        // WPF client area transparent and composites an unwanted light tint on some builds.
        TrySet(hwnd, DWMWA_SYSTEMBACKDROP_TYPE, 0); // DWMSBT_AUTO -> plain
    }

    private static void TrySet(IntPtr hwnd, int attribute, int value)
    {
        try { DwmSetWindowAttribute(hwnd, attribute, ref value, sizeof(int)); }
        catch { /* older Windows builds */ }
    }
}