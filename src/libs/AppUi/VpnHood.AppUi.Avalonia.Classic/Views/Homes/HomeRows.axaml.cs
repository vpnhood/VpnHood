using Avalonia.Interactivity;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Homes;

public partial class HomeRows : HomePart
{
    // off where the server or the location is a card beside the rows (SettingsDrawer)
    public bool HasServersRow {
        get => ServersButton.IsVisible;
        set => ServersButton.IsVisible = value;
    }

    public HomeRows()
    {
        InitializeComponent();
    }

    private void OnServersClick(object? sender, RoutedEventArgs e)
    {
        Host.OpenServers();
    }

    private void OnSplitCountriesClick(object? sender, RoutedEventArgs e)
    {
        Host.Navigate(new SplitCountriesView(Host));
    }

    private void OnSplitAppsClick(object? sender, RoutedEventArgs e)
    {
        Host.Navigate(new SplitAppsView(Host));
    }

    private void OnProtocolClick(object? sender, RoutedEventArgs e)
    {
        Host.Navigate(new ProtocolsView(Host));
    }

    private void OnPhoneClick(object? sender, RoutedEventArgs e)
    {
        Host.Navigate(new PairingView(Host));
    }
}
