using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace AICreditPulse.App.Services;

/// <summary>Dark title bar for the main window; DWM rounds the corners on Windows 11.</summary>
public static class WindowTheme
{
    private const int DwmwaUseImmersiveDarkMode = 20;
    private const int DwmwaUseImmersiveDarkModeBefore20H1 = 19;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(
        IntPtr hwnd, int attribute, ref int value, int size);

    public static void Apply(Window window)
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero) return;
            var dark = ThemeManager.IsDarkMode() ? 1 : 0;
            if (DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkMode, ref dark, sizeof(int)) != 0)
            {
                DwmSetWindowAttribute(hwnd, DwmwaUseImmersiveDarkModeBefore20H1, ref dark, sizeof(int));
            }
        }
        catch (Exception)
        {
            // A non-DWM session or older Windows build: leave the default title bar.
        }
    }
}
