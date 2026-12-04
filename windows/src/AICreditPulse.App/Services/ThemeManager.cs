using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace AICreditPulse.App.Services;

/// <summary>
/// Windows 11 follows the app theme setting; we mirror it by swapping the brush
/// resources rather than maintaining two full XAML trees.
/// </summary>
public static class ThemeManager
{
    public static void ApplySystemTheme()
    {
        var dark = IsDarkMode();
        if (!dark) return;
        Set("AppBackground", "#202020");
        Set("CardBackground", "#2B2B2B");
        Set("SubtleBackground", "#333333");
        Set("InputBackground", "#2A2A2A");
        Set("TextPrimary", "#F5F5F5");
        Set("TextSecondary", "#B0B0B0");
        Set("TextTertiary", "#8A8A8A");
        Set("Divider", "#3A3A3A");
        Set("Track", "#3A3A3A");
        Set("Accent", "#0F6CBD");
        Set("AccentHover", "#1A7FD4");
    }

    public static bool IsDarkMode()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static void Set(string key, string hex)
    {
        if (Application.Current is null) return;
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
        brush.Freeze();
        Application.Current.Resources[key] = brush;
    }
}
