using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Services.Updaters;
using VpnHood.AppLogic.Portal;
using VpnHood.AppLogic.Stores.MicrosoftStore;
using VpnHood.AppHosting.Avalonia.Desktop;
using VpnHood.AppHosting.Desktop;
using VpnHood.AppHosting.Desktop.WindowsVpnPlugin;
using VpnHood.AppUi.Avalonia.Classic;

namespace VpnHood.App.Connect.Windows.Microsoft;

// The Microsoft Store head, which is the answers WindowsVpnPluginDesktopHost cannot give: the app's
// options and the UI to show. Everything else - the app in the window's process, Windows' VPN host
// holding the tunnel - is the host's.
internal static class App
{
    [STAThread]
    private static int Main(string[] args)
    {
        return WindowsVpnPluginDesktopHost.Run(args, new DesktopInitParams {
            AppId = AppConstants.AppId,
            AppName = AppConstants.AppName,
            AppVersion = Version.Parse(AppConstants.AppVersion),
            AppOptionsFactory = CreateAppOptions,
            IsAddAccessKeySupported = ConnectAppOptions.IsAddAccessKeySupported,
            Ui = new AvaloniaDesktopUi<ClassicAvaloniaApp>()
        });
    }

    // The product's options, and the Store's lines on top: its own update, offered once its automatic update
    // has had PromptDelay, and its rating dialog; usage data only after the person's own tick, in every
    // region (Store Policies 10.5.2). Microsoft lets a non-game app on PCs sell through its own shop (10.8.1
    // and 10.8.6), so the website edition's: a typed code and the portal's checkout in the browser. The
    // Store's add-ons (MicrosoftStoreBillingProvider) wait: Partner Center submits no paid add-on before the
    // account's payout and tax profiles are set up.
    private static AppOptions CreateAppOptions(AppOptionsContext context)
    {
        var appConfigs = ConnectAppConfigs.Load(typeof(App).Assembly);
        var options = ConnectAppOptions.Create(context, appConfigs);
        options.IsAnonymousTrackerOptInRequired = true;
        options.UserReviewProvider = new MicrosoftStoreInAppUserReviewProvider();
        options.UpdaterOptions = new AppUpdaterOptions {
            UpdaterProvider = new MicrosoftStoreAppUpdaterProvider()
        };
        options.Premium = ConnectAppOptions.CreatePremium(allowImportAccessCode: true, isPurchaseUrlSupported: true);
        // the portal's own sign-in, and its checkout in the browser of the person at the window
        options.AccountProvider = PortalAccountProvider.Create(new PortalAccountOptions {
            PortalBaseUrl = appConfigs.PortalBaseUri,
            PackageName = context.AppId,
            Storage = context.NoBackupStorage,
            AuthenticationExternalProviders = [new DesktopWebAuthenticationProvider()], // the portal's own page, once it has one
            UseWebBilling = true
        });
        return options;
    }
}
