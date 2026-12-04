using System.Windows.Media;
using System.Windows.Media.Imaging;
using AICreditPulse.Core;

namespace AICreditPulse.App.Services;

public static class IconFactory
{
    private static readonly Dictionary<string, ImageSource> Cache = new(StringComparer.Ordinal);

    public static ImageSource TrayIcon(MenubarStatus status) =>
        Load($"tray-{MenubarStatusMath.Color(status)}.ico");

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
