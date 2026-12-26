using VpnHood.AppLogic.App.Utils;
using Android.Runtime;
using VpnHood.AppLogic.Accounts.Web.Android;
using VpnHood.AppLogic.Api.Accounts;
using VpnHood.AppLogic.App;
using VpnHood.AppUi.Avalonia.Classic;
using VpnHood.AppHosting.Avalonia.Android;
using VpnHood.AppLogic.App.Android.Constants;
using VpnHood.AppLogic.Portal;
using VpnHood.AppLogic.App.Services.Updaters;
using VpnHood.AppLogic.Stores.AndroidWeb;

namespace VpnHood.App.Connect.Android.Web;

[Application(
    Label = AppConstants.AppName,
    Icon = AndroidAppConstants.Icon,
    Banner = AndroidAppConstants.Banner,
    NetworkSecurityConfig = AndroidAppConstants.NetworkSecurityConfig,
    SupportsRtl = AndroidAppConstants.SupportsRtl,
    AllowBackup = AndroidAppConstants.AllowBackup)]
// The Avalonia UI's Application: it starts the app from the params below, then the UI, which
// MainActivity shows.
public class App(IntPtr javaReference, JniHandleOwnership transfer)
    : AndroidAvaloniaApplication<ClassicAvaloniaApp>(javaReference, transfer)
{
    // Called by the platform only in the app's own process: never in the VPN service's or the tile's.
    protected override AppInitParams CreateInitParams()
    {
        var appConfigs = ConnectAppConfigs.Load(typeof(App).Assembly);
        return new AppInitParams {
            AppId = PackageName ?? throw new InvalidOperationException("The app has no package name."),
            AppName = AppConstants.AppName,
            AppVersion = Version.Parse(AppConstants.AppVersion),
            StorageFolderName = "VpnHoodConnect", // what every shipped build has used
            AppOptionsFactory = context => CreateAppOptions(context, appConfigs)
        };
    }

    // The product's options, and this channel's lines on top: the APK from GitHub.
    private static AppOptions CreateAppOptions(AppOptionsContext context, ConnectAppConfigs appConfigs)
    {
        var options = ConnectAppOptions.Create(context, appConfigs);
        // Nothing forbids a typed code on this channel (App Review 3.1.1 binds the App Store head
        // only), and it is not shipped through a store, so an operator may point its buyers at its
        // own shop.
        options.Premium = ConnectAppOptions.CreatePremium(allowImportAccessCode: true, isPurchaseUrlSupported: true);
        // The portal's own sign-in, deliberately: an Android OAuth client of Google's is bound to a package name
        // AND a signing certificate, and this sideloaded build shares neither with the Play build. Plans priced
        // by the portal, checkout in the browser
        options.AccountProvider = PortalAccountProvider.Create(new PortalAccountOptions {
            PortalBaseUrl = appConfigs.PortalBaseUri,
            PackageName = context.AppId,
            Storage = context.NoBackupStorage,
            AuthenticationExternalProviders = [new AndroidWebAuthenticationProvider()], // the portal's own page, once it has one
            UseWebBilling = true
        });
        options.UpdaterOptions = new AppUpdaterOptions {
            UpdateInfoUrl = appConfigs.GetUpdateInfoUrl(AppConstants.PackageTitle, AndroidWebAppUpdaterProvider.FeedDistribution),
            // the notice downloads the APK and installs it, rather than opening the site; not over a
            // store's install, whose notice keeps the site's link
            UpdaterProvider = AndroidWebAppUpdaterProvider.Create()
        };
        return options;
    }
}