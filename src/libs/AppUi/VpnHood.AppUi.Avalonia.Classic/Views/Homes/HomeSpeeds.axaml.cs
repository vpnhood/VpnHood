using Avalonia.Interactivity;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Homes;

public partial class HomeSpeeds : HomePart
{
    public HomeSpeeds()
    {
        InitializeComponent();
    }

    private void OnStatisticsClick(object? sender, RoutedEventArgs e)
    {
        if (ViewModel.IsConnected)
            Host.Navigate(new StatisticsView(Host));
    }
}
