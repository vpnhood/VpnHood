using VpnHood.AppLogic.App.Utils;
using Android.Runtime;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.Accounts;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppUi.Avalonia.Classic;
using VpnHood.AppHosting.Avalonia.Android;
using VpnHood.AppLogic.App.Android.Constants;
using VpnHood.AppLogic.Portal;
using VpnHood.AppLogic.App.Services.Updaters;
using VpnHood.AppLogic.Stores.AndroidWeb;
using VpnHood.Net.Toolkit.Logging;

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
        options.AccountProvider = CreateAppAccountProvider(appConfigs, context);
        options.UpdaterOptions = new AppUpdaterOptions {
            UpdateInfoUrl = appConfigs.GetUpdateInfoUrl(AppConstants.PackageTitle, AndroidWebAppUpdaterProvider.FeedDistribution),
            // the notice downloads the APK and installs it, rather than opening the site; not over a
            // store's install, whose notice keeps the site's link
            UpdaterProvider = AndroidWebAppUpdaterProvider.Create()
        };
        return options;
    }

    private static IAccountProvider? CreateAppAccountProvider(ConnectAppConfigs appConfigs, AppOptionsContext context)
    {
        try {
            // no Portal configured — ship without account features rather than half-wired ones
            if (appConfigs.PortalBaseUri == null) {
                VhLogger.Instance.LogWarning("PortalBaseUri is not configured. Account features are disabled.");
                return null;
            }

            // No Google sign-in on this head, deliberately: an Android OAuth client is bound to a
            // package name AND signing certificate, and this sideloaded build shares neither with
            // the Play build. The portal's own password sign-in serves.
            var portalAuthenticationProvider = new PortalAuthenticationProvider(context.NoBackupStorage,
                appConfigs.PortalBaseUri, context.AppId, []);

            // the web-distribution store: plans priced by the portal, checkout in the browser
            var webBillingProvider = new PortalWebBillingProvider(appConfigs.PortalBaseUri, context.AppId,
                authenticationProvider: portalAuthenticationProvider);

            return new PortalAccountProvider(portalAuthenticationProvider, billingProvider: webBillingProvider,
                portalBaseUrl: appConfigs.PortalBaseUri, packageName: context.AppId);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not create AccountService.");
            return null;
        }
    }
}