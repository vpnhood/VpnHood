using Avalonia;
using Avalonia.Layout;
using VpnHood.AppUi.Common;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;

namespace VpnHood.App.StoreScreenshots;

// The Avalonia UI's pages by route: the screenshot config names a screen by its route,
// and this is the one place that says which
// view that is here. The home is the page the host starts on, so its route opens nothing.
internal static class PageRoutes
{
    private static readonly Dictionary<string, Func<MainView, IPage>> Pages = new(StringComparer.OrdinalIgnoreCase) {
        // the menu and a message are not pages; each is the app's own control shown as one
        // (ControlPage), for a picture of it - a dialog over a page fails the run
        ["/menu"] = host => new ControlPage(new DrawerView(host)),
        ["/diagnose-finished"] = host => new ControlPage(new ErrorDialog(host,
            new ErrorMessage.Dialog(Strings.Current.DiagnoseFinishedNoErrorMsg, ErrorAction.OpenReport)) {
            VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Stretch, Margin = new Thickness(20, 0)
        }),
        ["/servers"] = host => new LocationsView(host.ViewModel, host),
        ["/servers/extend-session"] = host => new ExtendSessionView(host),
        ["/protocols"] = host => new ProtocolsView(host),
        ["/protocols/cloak-mode"] = host => FeaturePages.CloakMode(host, isPrompt: false),
        ["/split-tunneling"] = host => new SplitTunnelingView(host),
        ["/split-tunneling/split-apps"] = host => new SplitAppsView(host),
        ["/split-tunneling/split-countries"] = host => new SplitCountriesView(host),
        ["/split-tunneling/split-dns"] = host => new SplitDnsView(host),
        ["/split-tunneling/split-domains"] = SplitDomainsView.Create,
        ["/split-tunneling/split-ips-via-device"] = SplitIpsViaDeviceView.Create,
        ["/split-tunneling/split-ips-via-app"] = SplitIpsViaAppView.Create,
        ["/split-tunneling/split-ipv6"] = host => new SplitIpv6View(host),
        ["/split-tunneling/split-local-network"] = host => new SplitLocalNetworkView(host),
        ["/dns"] = DnsView.Create,
        ["/dns/private-dns"] = FeaturePages.PrivateDns,
        ["/settings"] = host => new SettingsView(host),
        ["/settings/language"] = host => new LanguageView(host),
        ["/settings/notifications"] = FeaturePages.Notifications,
        ["/settings/quick-launch"] = FeaturePages.QuickLaunch,
        ["/settings/kill-switch"] = FeaturePages.KillSwitch,
        ["/settings/always-on"] = FeaturePages.AlwaysOn,
        ["/settings/proxies"] = host => new ProxiesView(host),
        ["/settings/privacy"] = host => new PrivacyView(host),
        ["/statistics"] = host => new StatisticsView(host),
        ["/privacy-policy"] = host => new PrivacyPolicyView(host),
        ["/credits"] = host => new CreditsView(host),
        ["/purchase-subscription"] = host => new PurchaseSubscriptionView(host, null),
        ["/user/account"] = host => new AccountView(host),
        ["/remote-access"] = host => new PairingView(host)
    };

    // Drawn for a store's reviewers only - the App Store's subscription screenshot - and never in a
    // public listing, whose pictures stay for months: the purchase page shows prices, and prices
    // change. A store set that names one fails (StoreConfig.Load).
    private static readonly HashSet<string> ReviewOnly = new(StringComparer.OrdinalIgnoreCase) { "/purchase-subscription" };

    public static bool IsReviewOnly(string route) => ReviewOnly.Contains(route.TrimEnd('/'));

    public static bool IsHome(string route) => route.TrimEnd('/') == "";

    public static IPage Open(string route, MainView host)
    {
        var key = route.TrimEnd('/');
        if (!Pages.TryGetValue(key, out var open))
            throw new ArgumentException($"No page is known for route '{route}'. Known: /, {string.Join(", ", Pages.Keys.Order())}.");
        var page = open(host);
        host.Navigate(page);
        return page;
    }
}
