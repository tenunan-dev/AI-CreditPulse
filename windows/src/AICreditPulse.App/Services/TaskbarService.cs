using System.Windows;
using System.Windows.Shell;
using AICreditPulse.App.ViewModels;

namespace AICreditPulse.App.Services;

/// <summary>
/// Taskbar integration: jump-list tasks for the main actions and a status dot
/// overlaid on the window's taskbar button. Windows 11 does not allow third-party
/// taskbar widgets, so this is the supported, non-invasive taskbar presence.
/// </summary>
public static class TaskbarService
{
    private static Window? _window;

    public static void Install(AppState state)
    {
        BuildJumpList();
        state.StateChanged += (_, _) => UpdateOverlay();
    }

    public static void Attach(Window window)
    {
        _window = window;
        window.TaskbarItemInfo ??= new TaskbarItemInfo();
        UpdateOverlay();
    }

    private static void UpdateOverlay()
    {
        if (_window?.TaskbarItemInfo is not { } info) return;
        info.Overlay = IconFactory.OverlayIcon(AppState.Instance.WorstStatus);
        info.Description = AppState.Instance.StatusSummary;
    }

    private static void BuildJumpList()
    {
        try
        {
            var exe = StartupRegistration.ExecutablePath;
            if (string.IsNullOrEmpty(exe)) return;
            var list = new JumpList
            {
                ShowFrequentCategory = false,
                ShowRecentCategory = false,
            };
            list.JumpItems.Add(new JumpTask
            {
                Title = "Open dashboard",
                Description = "Open the AI CreditPulse window",
                ApplicationPath = exe,
                Arguments = "--open",
                IconResourcePath = exe,
                IconResourceIndex = 0,
            });
            list.JumpItems.Add(new JumpTask
            {
                Title = "Refresh now",
                Description = "Fetch fresh balances from every provider",
                ApplicationPath = exe,
                Arguments = "--refresh",
                IconResourcePath = exe,
                IconResourceIndex = 0,
            });
            list.JumpItems.Add(new JumpTask
            {
                Title = "Quit AI CreditPulse",
                Description = "Stop the tray agent",
                ApplicationPath = exe,
                Arguments = "--quit",
                IconResourcePath = exe,
                IconResourceIndex = 0,
            });
            JumpList.SetJumpList(Application.Current, list);
        }
        catch (Exception)
        {
            // Jump lists are optional shell integration.
        }
    }
}
