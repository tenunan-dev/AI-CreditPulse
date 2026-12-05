using System.Windows;
using System.Windows.Controls;
using AICreditPulse.App.ViewModels;
using AICreditPulse.App.Views;
using AICreditPulse.Core;
using Hardcodet.Wpf.TaskbarNotification;

namespace AICreditPulse.App.Services;

/// <summary>
/// The notification-area gauge. Left click opens the compact flyout (the macOS
/// menu bar dropdown), right click opens the menu, double click opens the main
/// window. The icon is tinted by the worst visible provider status.
/// </summary>
public sealed class TrayController : IDisposable
{
    private readonly AppState _state;
    private readonly Action _openDashboard;
    private readonly Action _quit;
    private TaskbarIcon? _icon;
    private MenuItem? _startupItem;
    private MenubarStatus _lastStatus = (MenubarStatus)(-1);
    private bool _disposed;
    private FlyoutView? _flyout;
    private NativeMethods.POINT _anchor;

    public TrayController(AppState state, Action openDashboard, Action quit)
    {
        _state = state;
        _openDashboard = openDashboard;
        _quit = quit;
    }

    public void Install()
    {
        var flyout = new FlyoutView { DataContext = _state };
        _flyout = flyout;
        var menu = BuildMenu();
        _icon = new TaskbarIcon
        {
            Icon = IconFactory.TrayDrawingIcon(_state.WorstStatus),
            DataContext = _state,
            ToolTipText = BuildTooltip(),
            TrayPopup = flyout,
            PopupActivation = PopupActivationMode.LeftClick,
            MenuActivation = PopupActivationMode.RightClick,
            NoLeftClickDelay = true,
            DoubleClickCommand = new RelayCommand(_openDashboard),
            ContextMenu = menu,
        };
        // Remember where the icon was clicked; the flyout is placed against the
        // taskbar of that monitor once it has a window.
        _icon.TrayLeftMouseUp += (_, _) => NativeMethods.GetCursorPos(out _anchor);
        _icon.TrayPopupOpen += (_, _) =>
        {
            if (_anchor.X == 0 && _anchor.Y == 0) NativeMethods.GetCursorPos(out _anchor);
            _ = _state.RefreshAsync();
            Update();
            flyout.Dispatcher.BeginInvoke(PlaceFlyout, System.Windows.Threading.DispatcherPriority.Loaded);
        };
        // Rows change height after a refresh; WPF then re-runs its own placement.
        flyout.SizeChanged += (_, _) =>
        {
            if (_icon?.TrayPopupResolved?.IsOpen == true)
            {
                flyout.Dispatcher.BeginInvoke(PlaceFlyout, System.Windows.Threading.DispatcherPriority.Loaded);
            }
        };
        // Display scaling changed: reload the icon frame for the new size.
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        _icon.TrayBalloonTipClicked += (_, _) => _openDashboard();
        _state.StateChanged += OnStateChanged;
        _state.AlertsRaised += OnAlerts;
        _lastStatus = _state.WorstStatus;
    }

    private ContextMenu BuildMenu()
    {
        var menu = new ContextMenu();

        var open = new MenuItem { Header = "Open AI CreditPulse" };
        open.Click += (_, _) => _openDashboard();
        menu.Items.Add(open);

        var refresh = new MenuItem { Header = "Refresh now" };
        refresh.Click += async (_, _) => await _state.RefreshAsync(force: true);
        menu.Items.Add(refresh);

        menu.Items.Add(new Separator());

        _startupItem = new MenuItem
        {
            Header = "Start with Windows",
            IsCheckable = true,
            IsChecked = StartupRegistration.IsEnabled,
        };
        _startupItem.Click += (_, _) =>
        {
            _state.StartWithWindows = _startupItem.IsChecked;
            _startupItem.IsChecked = StartupRegistration.IsEnabled;
        };
        menu.Items.Add(_startupItem);

        menu.Items.Add(new Separator());

        var quit = new MenuItem { Header = "Quit" };
        quit.Click += (_, _) => _quit();
        menu.Items.Add(quit);

        menu.Opened += (_, _) =>
        {
            if (_startupItem is not null) _startupItem.IsChecked = StartupRegistration.IsEnabled;
        };
        return menu;
    }

    private void OnStateChanged(object? sender, EventArgs e) => Update();

    // One notification per refresh; Windows truncates long balloon text.
    private void OnAlerts(object? sender, IReadOnlyList<Core.LimitAlert> alerts)
    {
        var text = string.Join("\n", alerts.Select(a => $"{a.Label}: {a.Message}"));
        ShowBalloon("AI CreditPulse — provider at its limit",
            text.Length <= 250 ? text : text[..247] + "…");
    }

    private void OnDisplaySettingsChanged(object? sender, EventArgs e) =>
        System.Windows.Application.Current?.Dispatcher.BeginInvoke(() =>
        {
            if (_icon is null) return;
            _icon.Icon = IconFactory.TrayDrawingIcon(_state.WorstStatus);
        });

    private void PlaceFlyout()
    {
        if (_flyout is null || _icon?.TrayPopupResolved?.IsOpen != true) return;
        FlyoutPlacement.Apply(_flyout, _anchor);
    }

    /// <summary>Opens the flyout programmatically (self-test).</summary>
    public void ShowFlyout()
    {
        NativeMethods.GetCursorPos(out _anchor);
        _icon?.ShowTrayPopup();
    }

    public bool IsTrayIconCreated => _icon?.IsTaskbarIconCreated == true;
    public bool IsFlyoutOpen => _icon?.TrayPopupResolved?.IsOpen == true;

    private void Update()
    {
        if (_icon is null) return;
        var status = _state.WorstStatus;
        if (status != _lastStatus)
        {
            _icon.Icon = IconFactory.TrayDrawingIcon(status);
            _lastStatus = status;
        }
        _icon.ToolTipText = BuildTooltip();
    }

    private string BuildTooltip()
    {
        var text = $"{_state.TotalText} · {_state.StatusSummary}";
        return text.Length <= 120 ? text : text[..117] + "…";
    }

    public void CloseFlyout()
    {
        try { _icon?.CloseTrayPopup(); } catch (Exception) { }
    }

    public void ShowBalloon(string title, string message)
    {
        try
        {
            _icon?.ShowBalloonTip(title, message, BalloonIcon.Info);
        }
        catch (Exception)
        {
            // Notifications can be disabled by policy; never fail the app for a hint.
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _state.StateChanged -= OnStateChanged;
        _state.AlertsRaised -= OnAlerts;
        Microsoft.Win32.SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
        _icon?.Dispose();
        _icon = null;
    }
}
