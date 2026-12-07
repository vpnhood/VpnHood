using Avalonia.Controls;
using Avalonia.Interactivity;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Common;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

public partial class CreditsView : UserControl, IPage
{
    private readonly MainView _host;

    public CreditsView(MainView host)
    {
        _host = host;
        InitializeComponent();
        var descriptor = VhApp.Descriptor;
        // a fork that hides the menu's "Powered by" hides this too, and owes the LGPL's notice elsewhere
        EngineCard.IsVisible = descriptor.ShowPoweredBy;
        EngineText.Text = Strings.Current.CreditsEngineDesc(descriptor.AppName);
        // IP2Location's own wording, which its license asks for with the product's name
        Ip2LocationText.Text = $"{descriptor.AppName} uses the IP2Location LITE database for IP geolocation.";
    }

    public void FocusDefault()
    {
        Header.FocusBack();
    }

    private async void OnEngineClick(object? sender, RoutedEventArgs e)
    {
        try {
            await _host.OpenLink(new Uri(DrawerView.EngineUrl), Strings.Current.VpnhoodEngine, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnEngineLicenseClick(object? sender, RoutedEventArgs e)
    {
        try {
            await _host.OpenLink(new Uri("https://www.gnu.org/licenses/old-licenses/lgpl-2.1.html"), "GNU LGPL 2.1", CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnIp2LocationClick(object? sender, RoutedEventArgs e)
    {
        try {
            await _host.OpenLink(new Uri("https://www.ip2location.com"), "IP2Location", CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnLicenseClick(object? sender, RoutedEventArgs e)
    {
        try {
            await _host.OpenLink(new Uri("https://creativecommons.org/licenses/by-sa/4.0/"), "CC BY-SA 4.0", CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }
}
