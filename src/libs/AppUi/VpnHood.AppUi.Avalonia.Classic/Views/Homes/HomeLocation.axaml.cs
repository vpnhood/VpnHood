using Avalonia.Interactivity;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Homes;

public partial class HomeLocation : HomePart
{
    public HomeLocation()
    {
        InitializeComponent();
    }

    private void OnServersClick(object? sender, RoutedEventArgs e)
    {
        Host.OpenServers();
    }
}
