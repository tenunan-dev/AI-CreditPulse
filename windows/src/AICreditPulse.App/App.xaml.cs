using System.IO;
using System.Windows;
using System.Windows.Threading;
using AICreditPulse.App.Services;
using AICreditPulse.App.Views;
using AICreditPulse.App.ViewModels;
using AICreditPulse.Core.Storage;

namespace AICreditPulse.App;

public partial class App : Application
{
    private SingleInstance? _singleInstance;
    private TrayController? _tray;
    private MainWindow? _mainWindow;

    public bool IsQuitting { get; private set; }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // CI UI smoke: sandboxed data folder, no single-instance hand-off, no tray
        // hint, exits with the verdict. Must run before EnvStore is touched.
        if (SelfTest.IsRequested(e.Args))
        {
            var sandbox = SelfTest.PrepareSandbox();
            ThemeManager.ApplySystemTheme();
            Dispatcher.BeginInvoke(async () => Shutdown(await SelfTest.RunAsync(this, e.Args, sandbox)));
            return;
        }

        ThemeManager.ApplySystemTheme();

        _singleInstance = new SingleInstance();
        if (!_singleInstance.TryAcquire(e.Args, HandleCommand))
        {
            Shutdown();
            return;
        }

        // `--quit` with no agent running (the installer/uninstaller send it before
        // replacing files) must not start a fresh agent.
        if (e.Args.Any(a => a.Equals("--quit", StringComparison.OrdinalIgnoreCase)))
        {
            Shutdown();
            return;
        }

        // Rev. 1 previews stored data under "AI Credit Pulse"; the product folder
        // is "AI CreditPulse" (as on macOS). Move it before anything opens .env.
        EnvStore.MigrateLegacyDirectory();

        DispatcherUnhandledException += (_, args) =>
        {
            Log(args.Exception);
            args.Handled = true;
        };
        SessionEnding += (_, _) => Quit();

        var state = AppState.Instance;
        state.Initialize(AppSettings.Load());
        state.Start();

        _tray = new TrayController(state, OpenDashboard, Quit);
        _tray.Install();
        TaskbarService.Install(state);

        var args = e.Args;
        var open = args.Contains("--open", StringComparer.OrdinalIgnoreCase);
        var autoStart = args.Contains("--autostart", StringComparer.OrdinalIgnoreCase);
        if (open)
        {
            OpenDashboard();
        }
        else if (autoStart)
        {
            if (!state.Settings.HideWindowAtLoginLaunch) OpenDashboard();
        }
        else if (state.Settings.ShowWindowOnLaunch)
        {
            OpenDashboard();
        }

        // "Keep on taskbar": a silent start still puts a (minimised) button on
        // the taskbar; toggling the setting applies immediately.
        EnsureTaskbarPresence();
        state.PropertyChanged += (_, args) =>
        {
            if (args.PropertyName == nameof(AppState.KeepOnTaskbar)) EnsureTaskbarPresence();
        };

        if (!state.Settings.HasShownTrayHint)
        {
            var hint = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1.5) };
            hint.Tick += (_, _) =>
            {
                hint.Stop();
                _tray?.ShowBalloon("AI CreditPulse is still running",
                    "Close the window any time — the gauge stays here. Double-click to reopen.");
                state.Settings.HasShownTrayHint = true;
                state.Settings.Save();
            };
            hint.Start();
        }
    }

    public void OpenDashboard()
    {
        if (IsQuitting) return;
        _tray?.CloseFlyout();
        EnsureMainWindow();
        if (!_mainWindow!.IsVisible) _mainWindow.Show();
        if (_mainWindow.WindowState == WindowState.Minimized)
        {
            _mainWindow.WindowState = WindowState.Normal;
        }
        _mainWindow.Activate();
    }

    private MainWindow EnsureMainWindow()
    {
        if (_mainWindow is null)
        {
            _mainWindow = new MainWindow { DataContext = AppState.Instance };
            TaskbarService.Attach(_mainWindow);
        }
        return _mainWindow;
    }

    /// <summary>With "Keep on taskbar" on, make sure a (minimised) window exists so
    /// the taskbar button, overlay and jump list are always there.</summary>
    private void EnsureTaskbarPresence()
    {
        if (IsQuitting || !AppState.Instance.KeepOnTaskbar) return;
        var window = EnsureMainWindow();
        if (window.IsVisible) return;
        window.ShowActivated = false;
        window.WindowState = WindowState.Minimized;
        window.Show();
        window.ShowActivated = true;
    }

    public void RefreshNow()
    {
        _ = AppState.Instance.RefreshAsync(force: true);
    }

    public void CloseFlyout() => _tray?.CloseFlyout();

    public void Quit()
    {
        if (IsQuitting) return;
        IsQuitting = true;
        _mainWindow?.CloseForQuit();
        _tray?.Dispose();
        AppState.Instance.Shutdown();
        Shutdown();
    }

    private void HandleCommand(string[] args)
    {
        if (args.Any(a => a.Equals("--quit", StringComparison.OrdinalIgnoreCase)))
        {
            Quit();
            return;
        }

        // A startup entry racing an already-running agent is a silent no-op.
        if (args.Any(a => a.Equals("--autostart", StringComparison.OrdinalIgnoreCase))) return;

        var handled = false;
        if (args.Any(a => a.Equals("--open", StringComparison.OrdinalIgnoreCase)))
        {
            OpenDashboard();
            handled = true;
        }
        if (args.Any(a => a.Equals("--refresh", StringComparison.OrdinalIgnoreCase)))
        {
            RefreshNow();
            handled = true;
        }
        // A second plain launch (desktop shortcut) should surface the agent,
        // exactly like macOS applicationShouldHandleReopen.
        if (!handled) OpenDashboard();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        AppState.Instance.Shutdown();
        _tray?.Dispose();
        _singleInstance?.Dispose();
        base.OnExit(e);
    }

    private static void Log(Exception exception)
    {
        try
        {
            Directory.CreateDirectory(EnvStore.DataDirectory);
            File.AppendAllText(Path.Combine(EnvStore.DataDirectory, "error.log"),
                $"[{DateTimeOffset.Now:O}] {exception}\n\n");
        }
        catch (Exception)
        {
            // Logging must never take the app down.
        }
    }
}
