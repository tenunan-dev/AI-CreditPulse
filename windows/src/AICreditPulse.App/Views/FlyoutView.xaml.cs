using System.Windows.Controls;

namespace AICreditPulse.App.Views;

public partial class FlyoutView : UserControl
{
    public FlyoutView()
    {
        InitializeComponent();
    }

    private void Refresh_Click(object sender, System.Windows.RoutedEventArgs e) =>
        (System.Windows.Application.Current as App)?.RefreshNow();

    private void Open_Click(object sender, System.Windows.RoutedEventArgs e)
    {
        if (System.Windows.Application.Current is not App app) return;
        app.CloseFlyout();
        app.OpenDashboard();
    }

    private void Quit_Click(object sender, System.Windows.RoutedEventArgs e) =>
        (System.Windows.Application.Current as App)?.Quit();
}
