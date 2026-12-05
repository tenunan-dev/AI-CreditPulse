using System.IO;
using System.Text;
using System.Text.Json;
using AICreditPulse.Core.Storage;

namespace AICreditPulse.App.Services;

/// <summary>
/// User preferences, stored next to the key file. The macOS build used
/// UserDefaults; Windows uses a small JSON file so the whole state is visible,
/// portable, and easy to reset with the app's data directory.
/// </summary>
public sealed class AppSettings
{
    public int RefreshMinutes { get; set; } = 2;
    public List<string> VisibleProviderIds { get; set; } = [];
    /// <summary>False means "all providers visible" (the first-run default).
    /// Once the user ticks/unticks a row, this becomes true and the list is authoritative.</summary>
    public bool VisibilityConfigured { get; set; }
    public bool ShowWindowOnLaunch { get; set; } = true;
    /// <summary>Windows tray convention: an automatic sign-in launch stays silent
    /// unless the user explicitly asks for the window.</summary>
    public bool HideWindowAtLoginLaunch { get; set; } = true;
    public bool HasShownTrayHint { get; set; }
    /// <summary>Off (default): closing the window hides it to the tray, like the
    /// macOS menu-bar agent. On: closing minimises it, so the taskbar button,
    /// its status overlay and jump list stay visible at all times.</summary>
    public bool KeepOnTaskbar { get; set; }
    /// <summary>Notify when a visible provider turns red. Off by default.</summary>
    public bool LimitAlertsEnabled { get; set; }
    /// <summary>Which alerts are muted, and until when (see LimitAlerts).</summary>
    public Dictionary<string, DateTimeOffset?> AlertState { get; set; } = new();

    public static string PathName => Path.Combine(EnvStore.DataDirectory, "settings.json");

    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        WriteIndented = true,
    };

    public static AppSettings Load()
    {
        try
        {
            if (!File.Exists(PathName)) return new AppSettings();
            var settings = (AppSettings?)JsonSerializer.Deserialize<AppSettings>(
                File.ReadAllText(PathName, Encoding.UTF8), Options) ?? new AppSettings();
            settings.Normalize();
            return settings;
        }
        catch (Exception)
        {
            return new AppSettings();
        }
    }

    public void Normalize()
    {
        if (RefreshMinutes is not (2 or 5 or 10)) RefreshMinutes = 2;
        VisibleProviderIds ??= [];
        AlertState ??= new();
        VisibleProviderIds = VisibleProviderIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(EnvStore.DataDirectory);
            Normalize();
            var temp = PathName + ".tmp-" + Guid.NewGuid().ToString("N");
            File.WriteAllText(temp, JsonSerializer.Serialize(this, Options), new UTF8Encoding(false));
            File.Move(temp, PathName, overwrite: true);
        }
        catch (Exception)
        {
            // Preferences are convenience state; a failed save must not break refresh.
        }
    }
}
