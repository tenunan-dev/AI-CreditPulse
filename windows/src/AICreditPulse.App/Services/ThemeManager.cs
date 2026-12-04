using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;

namespace AICreditPulse.App.Services;

/// <summary>
/// Follows the Windows app theme: light, dark, or high contrast. The palette is
/// swapped by replacing brush resources (every view uses DynamicResource), and
/// it updates live when the user changes the setting while the app runs.
/// High contrast uses the system colours so the user's contrast theme wins over
/// our palette.
/// </summary>
public static class ThemeManager
{
    public enum Mode { Light, Dark, HighContrast }

    public static Mode Current { get; private set; } = Mode.Light;

    public static event EventHandler? Changed;

    private static bool _listening;

    private static readonly Dictionary<string, string> Light = new()
    {
        ["AppBackground"] = "#F3F3F3",
        ["CardBackground"] = "#FFFFFF",
        ["SubtleBackground"] = "#F7F7F7",
        ["InputBackground"] = "#FFFFFF",
        ["TextPrimary"] = "#1B1B1B",
        ["TextSecondary"] = "#616161",
        ["TextTertiary"] = "#8A8A8A",
        ["Divider"] = "#E3E3E3",
        ["Track"] = "#E9E9E9",
        ["Accent"] = "#0067C0",
        ["AccentHover"] = "#005A9E",
    };

    private static readonly Dictionary<string, string> Dark = new()
    {
        ["AppBackground"] = "#202020",
        ["CardBackground"] = "#2B2B2B",
        ["SubtleBackground"] = "#333333",
        ["InputBackground"] = "#2A2A2A",
        ["TextPrimary"] = "#F5F5F5",
        ["TextSecondary"] = "#B0B0B0",
        ["TextTertiary"] = "#8A8A8A",
        ["Divider"] = "#3A3A3A",
        ["Track"] = "#3A3A3A",
        ["Accent"] = "#0F6CBD",
        ["AccentHover"] = "#1A7FD4",
    };

    /// <summary>Applies the current Windows theme and starts following changes.</summary>
    public static void ApplySystemTheme()
    {
        Apply(Detect());
        if (_listening) return;
        _listening = true;
        SystemEvents.UserPreferenceChanged += (_, e) =>
        {
            if (e.Category is not (UserPreferenceCategory.General or UserPreferenceCategory.Color
                or UserPreferenceCategory.Accessibility or UserPreferenceCategory.VisualStyle)) return;
            Application.Current?.Dispatcher.BeginInvoke(() =>
            {
                var mode = Detect();
                if (mode != Current) Apply(mode);
            });
        };
        SystemParameters.StaticPropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(SystemParameters.HighContrast)) return;
            Application.Current?.Dispatcher.BeginInvoke(() => Apply(Detect()));
        };
    }

    public static bool IsDarkMode() => Current == Mode.Dark;

    public static Mode Detect()
    {
        if (SystemParameters.HighContrast) return Mode.HighContrast;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            return key?.GetValue("AppsUseLightTheme") is int value && value == 0 ? Mode.Dark : Mode.Light;
        }
        catch (Exception)
        {
            return Mode.Light;
        }
    }

    public static void Apply(Mode mode)
    {
        if (Application.Current is null) return;
        Current = mode;
        if (mode == Mode.HighContrast)
        {
            Set("AppBackground", SystemColors.WindowBrush);
            Set("CardBackground", SystemColors.WindowBrush);
            Set("SubtleBackground", SystemColors.ControlBrush);
            Set("InputBackground", SystemColors.WindowBrush);
            Set("TextPrimary", SystemColors.WindowTextBrush);
            Set("TextSecondary", SystemColors.WindowTextBrush);
            Set("TextTertiary", SystemColors.GrayTextBrush);
            Set("Divider", SystemColors.WindowTextBrush);
            Set("Track", SystemColors.ControlBrush);
            Set("Accent", SystemColors.HighlightBrush);
            Set("AccentHover", SystemColors.HotTrackBrush);
        }
        else
        {
            foreach (var (key, hex) in mode == Mode.Dark ? Dark : Light)
            {
                var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex));
                brush.Freeze();
                Set(key, brush);
            }
        }
        Changed?.Invoke(null, EventArgs.Empty);
    }

    private static void Set(string key, Brush brush) => Application.Current.Resources[key] = brush;
}
