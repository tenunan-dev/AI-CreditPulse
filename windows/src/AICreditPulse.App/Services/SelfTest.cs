using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AICreditPulse.App.ViewModels;
using AICreditPulse.App.Views;
using AICreditPulse.Core.Models;
using AICreditPulse.Core.Storage;

namespace AICreditPulse.App.Services;

/// <summary>
/// <c>AICreditPulse.exe --selftest[=result.json]</c>: a UI smoke test for CI.
/// Starts the real shell against a throwaway data folder (never the user's
/// keys), shows the main window with every editor expanded, renders the flyout,
/// cycles the light/dark/high-contrast palettes and checks the flyout placement
/// maths. Any WPF data-binding error fails the run (it means a XAML binding
/// names a property that does not exist). The exit code is 0 on success, and a
/// JSON report is written for the CI log.
/// </summary>
public static class SelfTest
{
    private sealed record Result(string Name, bool Pass, string Detail = "");

    private sealed class BindingErrorListener : TraceListener
    {
        public List<string> Errors { get; } = [];
        public override void Write(string? message) { }
        public override void WriteLine(string? message)
        {
            if (string.IsNullOrWhiteSpace(message)) return;
            lock (Errors) Errors.Add(message);
        }
    }

    public static bool IsRequested(string[] args) =>
        args.Any(a => a.StartsWith("--selftest", StringComparison.OrdinalIgnoreCase));

    /// <summary>Must run before anything touches EnvStore.Shared.</summary>
    public static string PrepareSandbox()
    {
        var dir = Path.Combine(Path.GetTempPath(), "aicp-selftest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        EnvStore.OverridePath = Path.Combine(dir, ".env");
        return dir;
    }

    public static async Task<int> RunAsync(App app, string[] args, string sandbox)
    {
        var reportPath = args.Select(a => a.Split('=', 2))
            .FirstOrDefault(p => p[0].Equals("--selftest", StringComparison.OrdinalIgnoreCase) && p.Length == 2)?[1]
            ?? Path.Combine(Path.GetTempPath(), "aicreditpulse-selftest.json");
        var results = new List<Result>();
        void Check(string name, bool pass, string detail = "") => results.Add(new Result(name, pass, detail));

        var listener = new BindingErrorListener();
        PresentationTraceSources.Refresh();
        PresentationTraceSources.DataBindingSource.Listeners.Add(listener);
        PresentationTraceSources.DataBindingSource.Switch.Level = SourceLevels.Warning;

        TrayController? tray = null;
        try
        {
            var state = AppState.Instance;
            state.Initialize(AppSettings.Load());
            Check("data folder is the sandbox", EnvStore.DataDirectory == sandbox, EnvStore.DataDirectory);
            Check("nine builtin rows", state.BuiltinRows.Count == 9, state.BuiltinRows.Count.ToString());
            await state.RefreshAsync();
            Check("first refresh produced a result for every row",
                state.BuiltinRows.All(r => r.Result is not null));

            tray = new TrayController(state, () => { }, () => { });
            tray.Install();
            // Informational: a CI service session may have no notification area.
            results.Add(new Result("tray icon created (informational)", true, tray.IsTrayIconCreated.ToString()));

            var window = new MainWindow { DataContext = state };
            window.Show();
            foreach (var row in state.BuiltinRows) row.IsExpanded = true;
            var custom = state.AddCustomItem();
            custom.Url = "http://relay.example.test/balance";
            Check("http custom URL is flagged", custom.IsPlainHttp && custom.KeyDestinationText.Contains("WITHOUT"));
            await Idle();
            window.UpdateLayout();
            Check("main window rendered", window.IsVisible && window.ActualHeight > 0);

            var host = new Window
            {
                Content = new FlyoutView { DataContext = state },
                SizeToContent = SizeToContent.WidthAndHeight,
                ShowInTaskbar = false,
                WindowStyle = WindowStyle.None,
                Left = -10000,
                Top = -10000,
            };
            host.Show();
            await Idle();
            Check("flyout rendered", host.ActualWidth > 0 && host.ActualHeight > 0);

            // Sample rows: the bars must actually fill, and a picture of the
            // flyout is saved next to the report for a human to look at.
            var sample = state.BuiltinRows[0];
            sample.UpdateResult(new ProviderResult
            {
                Id = sample.Id, Label = sample.Label, Kind = ProviderKind.Usage, Unit = "%", Ok = true,
                Value = 48, Plan = "sample", Detail = "sample data",
                PrimaryUsagePercent = 48, WeeklyUsagePercent = 100, MonthlyUsagePercent = 93,
            });
            await Idle();
            host.UpdateLayout();
            var bars = Descendants<ProgressBar>(host).Take(3).ToList();
            var fills = bars.Select(b => b.Template.FindName("PART_Indicator", b) is FrameworkElement fill && b.ActualWidth > 0
                ? fill.ActualWidth / b.ActualWidth : -1).ToList();
            Check("usage bars fill to their percentage",
                fills.Count == 3 && Math.Abs(fills[0] - 0.48) < 0.05 && fills[1] > 0.95 && Math.Abs(fills[2] - 0.93) < 0.05,
                string.Join(" / ", fills.Select(f => f.ToString("0.00"))));
            int ShownRows() => Descendants<CheckBox>(host).Count(c => c.IsVisible);
            var hidden = state.BuiltinRows.Skip(3).ToList();
            foreach (var row in hidden) row.IsVisible = false;
            await Idle();
            host.UpdateLayout();
            Check("unticked providers leave the flyout", ShownRows() == 3, ShownRows().ToString());
            SavePng((FrameworkElement)host.Content, Path.ChangeExtension(Path.GetFullPath(reportPath), ".png"));
            foreach (var row in state.BuiltinRows) row.IsVisible = false;
            await Idle();
            Check("all unticked is reported", ShownRows() == 0 && !state.HasShownRows);
            foreach (var row in state.BuiltinRows) row.IsVisible = true;
            await Idle();
            host.Close();

            foreach (var mode in new[] { ThemeManager.Mode.Dark, ThemeManager.Mode.HighContrast, ThemeManager.Mode.Light })
            {
                ThemeManager.Apply(mode);
                await Idle();
            }
            Check("palettes apply without error", true);

            var bottom = FlyoutPlacement.Compute((0, 0, 1920, 1080), (0, 0, 1920, 1032), 1800, 1050, 420, 600, 4);
            Check("flyout sits above a bottom taskbar, inside the screen",
                bottom.Edge == FlyoutPlacement.Edge.Bottom && bottom.Y == 1032 - 600 - 4 && bottom.X == 1920 - 420 - 4,
                $"{bottom}");
            var left = FlyoutPlacement.Compute((-1920, 0, 0, 1080), (-1872, 0, 0, 1080), -1900, 200, 420, 600, 4);
            Check("flyout beside a left taskbar on a second monitor",
                left.Edge == FlyoutPlacement.Edge.Left && left.X == -1872 + 4 && left.Y == 4, $"{left}");

            state.CancelCustom(custom);
            window.CloseForQuit();
            await Idle();
        }
        catch (Exception error)
        {
            Check("no unhandled exception", false, error.ToString());
        }
        finally
        {
            tray?.Dispose();
            PresentationTraceSources.DataBindingSource.Listeners.Remove(listener);
        }

        List<string> bindingErrors;
        lock (listener.Errors) bindingErrors = listener.Errors.ToList();
        Check("no WPF data-binding errors", bindingErrors.Count == 0, $"{bindingErrors.Count} error(s)");

        var ok = results.All(r => r.Pass);
        var report = new
        {
            ok,
            checks = results.Select(r => new { name = r.Name, pass = r.Pass, detail = r.Detail }),
            bindingErrors,
        };
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(reportPath))!);
            File.WriteAllText(reportPath, JsonSerializer.Serialize(report, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception)
        {
            // The exit code still carries the verdict.
        }
        try { Directory.Delete(sandbox, recursive: true); } catch (Exception) { }
        return ok ? 0 : 1;
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject root) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) yield return match;
            foreach (var nested in Descendants<T>(child)) yield return nested;
        }
    }

    private static void SavePng(FrameworkElement element, string path)
    {
        var bitmap = new RenderTargetBitmap(
            (int)Math.Ceiling(element.ActualWidth * 2), (int)Math.Ceiling(element.ActualHeight * 2),
            192, 192, PixelFormats.Pbgra32);
        bitmap.Render(element);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var stream = File.Create(path);
        encoder.Save(stream);
    }

    private static Task Idle()
    {
        var done = new TaskCompletionSource();
        var timer = new DispatcherTimer(DispatcherPriority.ApplicationIdle) { Interval = TimeSpan.FromMilliseconds(400) };
        timer.Tick += (_, _) => { timer.Stop(); done.TrySetResult(); };
        timer.Start();
        return done.Task;
    }
}
