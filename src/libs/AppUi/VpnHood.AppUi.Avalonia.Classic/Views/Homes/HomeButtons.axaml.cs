using Avalonia.Interactivity;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Homes;

public partial class HomeButtons : HomePart
{
    public HomeButtons()
    {
        InitializeComponent();
    }

    private void OnProtocolClick(object? sender, RoutedEventArgs e)
    {
        Host.Navigate(new ProtocolsView(Host));
    }

    private void OnSplitCountriesClick(object? sender, RoutedEventArgs e)
    {
        Host.Navigate(new SplitCountriesView(Host));
    }

    private void OnSplitAppsClick(object? sender, RoutedEventArgs e)
    {
        Host.Navigate(new SplitAppsView(Host));
    }

    private void OnPhoneClick(object? sender, RoutedEventArgs e)
    {
        Host.Navigate(new PairingView(Host));
    }
}
