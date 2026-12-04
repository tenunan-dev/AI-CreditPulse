using System.Windows;
using System.Windows.Interop;
using static AICreditPulse.App.Services.NativeMethods;

namespace AICreditPulse.App.Services;

/// <summary>
/// Places the tray flyout like a Windows 11 system flyout: against the taskbar
/// edge of the monitor where the icon was clicked, centred on the click and
/// clamped to that monitor's work area. Hardcodet opens the popup at the cursor
/// (its top-left corner), which can overlap the taskbar or land on the wrong
/// monitor after a display change; this re-positions the popup window in
/// physical pixels, so mixed-DPI setups do not need DIP conversions.
/// </summary>
public static class FlyoutPlacement
{
    public enum Edge { Bottom, Top, Left, Right }

    /// <summary>Pure placement maths (unit-testable): top-left of a window of
    /// <paramref name="width"/> x <paramref name="height"/>.</summary>
    public static (int X, int Y, Edge Edge) Compute(
        (int Left, int Top, int Right, int Bottom) monitor,
        (int Left, int Top, int Right, int Bottom) work,
        int anchorX, int anchorY, int width, int height, int margin)
    {
        // The taskbar edge is where the work area is inset from the monitor.
        Edge edge;
        if (work.Bottom < monitor.Bottom) edge = Edge.Bottom;
        else if (work.Top > monitor.Top) edge = Edge.Top;
        else if (work.Left > monitor.Left) edge = Edge.Left;
        else if (work.Right < monitor.Right) edge = Edge.Right;
        else edge = Edge.Bottom; // auto-hide taskbar or taskbar on another monitor

        static int Clamp(int value, int min, int max) => max < min ? min : Math.Clamp(value, min, max);

        return edge switch
        {
            Edge.Top => (Clamp(anchorX - width / 2, work.Left + margin, work.Right - width - margin),
                         work.Top + margin, edge),
            Edge.Left => (work.Left + margin,
                          Clamp(anchorY - height / 2, work.Top + margin, work.Bottom - height - margin), edge),
            Edge.Right => (work.Right - width - margin,
                           Clamp(anchorY - height / 2, work.Top + margin, work.Bottom - height - margin), edge),
            _ => (Clamp(anchorX - width / 2, work.Left + margin, work.Right - width - margin),
                  work.Bottom - height - margin, edge),
        };
    }

    /// <summary>Moves the window hosting <paramref name="content"/> next to the anchor point.</summary>
    internal static bool Apply(FrameworkElement content, POINT anchor)
    {
        if (PresentationSource.FromVisual(content) is not HwndSource source) return false;
        var hwnd = source.Handle;
        if (hwnd == IntPtr.Zero || !GetWindowRect(hwnd, out var window)) return false;

        var info = new MONITORINFO { cbSize = System.Runtime.InteropServices.Marshal.SizeOf<MONITORINFO>() };
        if (!GetMonitorInfo(MonitorFromPoint(anchor, MONITOR_DEFAULTTONEAREST), ref info)) return false;

        var scale = source.CompositionTarget?.TransformToDevice.M11 ?? 1.0;
        var (x, y, _) = Compute(
            (info.rcMonitor.Left, info.rcMonitor.Top, info.rcMonitor.Right, info.rcMonitor.Bottom),
            (info.rcWork.Left, info.rcWork.Top, info.rcWork.Right, info.rcWork.Bottom),
            anchor.X, anchor.Y, window.Width, window.Height, (int)Math.Round(4 * scale));
        if (x == window.Left && y == window.Top) return true;
        return SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE);
    }
}
