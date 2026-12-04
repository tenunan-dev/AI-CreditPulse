using System.Windows.Media;
using System.Windows.Media.Imaging;
using AICreditPulse.Core;

namespace AICreditPulse.App.Services;

public static class IconFactory
{
    private static readonly Dictionary<string, ImageSource> Cache = new(StringComparer.Ordinal);

    public static ImageSource TrayIcon(MenubarStatus status) =>
        Load($"tray-{MenubarStatusMath.Color(status)}.ico");

    private static readonly Dictionary<(string, int), System.Drawing.Icon> TrayIcons = new();

    /// <summary>
    /// The tray gauge at the exact small-icon size for the current system DPI
    /// (16 px at 100%, 24 at 150%, 32 at 200%). Picking the matching ICO frame
    /// avoids the shell downscaling a 32 px frame, which looked soft at 100%.
    /// </summary>
    public static System.Drawing.Icon TrayDrawingIcon(MenubarStatus status)
    {
        var size = NativeMethods.SmallIconSize();
        var key = (MenubarStatusMath.Color(status), size);
        if (TrayIcons.TryGetValue(key, out var cached)) return cached;
        var uri = new Uri($"pack://application:,,,/Assets/tray-{key.Item1}.ico", UriKind.Absolute);
        using var stream = System.Windows.Application.GetResourceStream(uri)!.Stream;
        var icon = new System.Drawing.Icon(stream, size, size);
        TrayIcons[key] = icon;
        return icon;
    }

    public static ImageSource OverlayIcon(MenubarStatus status) =>
        Load($"overlay-{MenubarStatusMath.Color(status)}-16.png");

    public static ImageSource AppIcon => Load("app.ico");

    public static ImageSource Logo => Load("logo.png");

    private static ImageSource Load(string name)
    {
        if (Cache.TryGetValue(name, out var cached)) return cached;
        var uri = new Uri($"pack://application:,,,/Assets/{name}", UriKind.Absolute);
        var frame = BitmapFrame.Create(uri, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        frame.Freeze();
        Cache[name] = frame;
        return frame;
    }
}
