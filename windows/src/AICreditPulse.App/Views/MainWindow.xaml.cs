using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AICreditPulse.App.Services;
using AICreditPulse.App.ViewModels;
using AICreditPulse.Core.Storage;

namespace AICreditPulse.App.Views;

public partial class MainWindow : Window
{
    private bool _forceClose;

    public MainWindow()
    {
        InitializeComponent();
        Icon = IconFactory.AppIcon;
        SourceInitialized += (_, _) => WindowTheme.Apply(this);
        ThemeManager.Changed += OnThemeChanged;
        Closed += (_, _) => ThemeManager.Changed -= OnThemeChanged;
    }

    private void OnThemeChanged(object? sender, EventArgs e) => WindowTheme.Apply(this);

    public void CloseForQuit()
    {
        _forceClose = true;
        Close();
    }

    private void Window_Closing(object? sender, CancelEventArgs e)
    {
        if (_forceClose || (Application.Current as App)?.IsQuitting == true) return;
        // Closing the window leaves the tray agent and the refresh loop running.
        e.Cancel = true;
        if (AppState.Instance.KeepOnTaskbar)
        {
            // Stay on the taskbar: button, status overlay and jump list remain.
            WindowState = WindowState.Minimized;
        }
        else
        {
            Hide();
        }
    }

    private void Refresh_Click(object sender, RoutedEventArgs e) =>
        (Application.Current as App)?.RefreshNow();

    private void Quit_Click(object sender, RoutedEventArgs e) =>
        (Application.Current as App)?.Quit();

    private void OpenEnv_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            Process.Start(new ProcessStartInfo("notepad.exe", $"\"{EnvStore.DefaultPath}\"")
            {
                UseShellExecute = true,
            });
        }
        catch (Exception)
        {
            AppState.Instance.ReportStatus("Couldn't open the .env file");
        }
    }

    private void OpenLink_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string url } || string.IsNullOrWhiteSpace(url)) return;
        try
        {
            Process.Start(new ProcessStartInfo(url) { UseShellExecute = true });
        }
        catch (Exception)
        {
            AppState.Instance.ReportStatus("Couldn't open the browser");
        }
    }

    private void SaveBuiltinKey_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: ProviderRowViewModel row, Tag: PasswordBox box }) return;
        row.SaveKey(box.Password);
        box.Clear();
    }

    private void KeyBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || sender is not PasswordBox { DataContext: ProviderRowViewModel row } box) return;
        row.SaveKey(box.Password);
        box.Clear();
        e.Handled = true;
    }

    private void SaveCustomKey_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: CustomProviderViewModel item, Tag: PasswordBox box }) return;
        item.SaveKey(box.Password);
        box.Clear();
    }

    private void CustomKeyBox_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter ||
            sender is not PasswordBox { DataContext: CustomProviderViewModel item } box) return;
        item.SaveKey(box.Password);
        box.Clear();
        e.Handled = true;
    }

    private void AddCustom_Click(object sender, RoutedEventArgs e)
    {
        var item = AppState.Instance.AddCustomItem();
        item.IsExpanded = true;
    }

    private void SaveCustom_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CustomProviderViewModel item }) return;
        if (item.IsPlainHttp)
        {
            var answer = MessageBox.Show(this,
                $"{item.KeyDestinationText}\n\nSave this provider anyway?",
                "Unencrypted endpoint", MessageBoxButton.YesNo, MessageBoxImage.Warning,
                MessageBoxResult.No);
            if (answer != MessageBoxResult.Yes) return;
        }
        item.SaveConfig();
    }

    private void DeleteCustom_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: CustomProviderViewModel item }) return;
        var answer = MessageBox.Show(this,
            $"Delete the custom provider \"{item.Label}\" and its saved key?",
            "Delete custom provider", MessageBoxButton.YesNo, MessageBoxImage.Question);
        if (answer == MessageBoxResult.Yes) item.Delete();
    }

    private void CancelCustom_Click(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: CustomProviderViewModel item })
        {
            item.Cancel();
        }
    }
}
