using VpnHood.AppHosting.Avalonia.Ios;
using VpnHood.AppUi.Avalonia.Classic;
using VpnHood.AppLogic.App.Utils;
using Foundation;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.Accounts;
using VpnHood.AppLogic.Api.Device;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Accounts.Apple.Ios;
using VpnHood.AppLogic.Stores.AppStore;
using VpnHood.AppLogic.Stores.AppStore.Billing;
using VpnHood.AppLogic.App.Ios;
using VpnHood.AppLogic.Portal;
using VpnHood.AppLogic.App.Services.Updaters;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.App.Connect.Ios.Apple;

// The Avalonia UI's application delegate, on iOS and the Apple TV: it starts the app from the params below
// as launching finishes, then the UI, which takes its TV layout on a TV (IosDevice.IsTv).
[Register("AppDelegate")]
public class AppDelegate : IosAvaloniaAppDelegate<ClassicAvaloniaApp>
{
    // The folder in the sandbox that every shipped build has kept its settings and saved keys in: the
    // app's name as it was before the name came from the app's identity. iOS paths are case-sensitive
    // and the app's Documents folder outlives updates, so another folder would orphan every install's
    // settings. Frozen; the name may change, this may not.
    // ReSharper disable once HeuristicUnreachableCode
    private const string StorageFolderName = AppConstants.IsDebugMode ? "VpnHood! Connect (DEBUG)" : "VpnHood! Connect";

    // The platform builds the device from the App Group and the extension's bundle id (VpnHoodIosApp).
    protected override IosInitParams CreateInitParams()
    {
        return new IosInitParams {
            // the bundle's own id, which the build took from the app's identity
            AppId = NSBundle.MainBundle.BundleIdentifier ??
                    throw new InvalidOperationException("The app's bundle has no identifier."),
            AppName = AppConstants.AppName,
            AppVersion = Version.Parse(AppConstants.AppVersion),
            StorageFolderName = StorageFolderName,
            AppGroupId = AppConstants.AppGroupId,
            ProviderBundleId = AppConstants.ProviderBundleId,
            AppOptionsFactory = BuildAppOptions
        };
    }

    // The product's options, and the App Store's lines on top.
    private static AppOptions BuildAppOptions(AppOptionsContext context)
    {
        // The product's settings, as every Connect head loads them, with this head's own built-in key.
        var appConfigs = ConnectAppConfigs.Load(typeof(AppDelegate).Assembly);
        var options = ConnectAppOptions.Create(context, appConfigs);

        // Apple does not allow a VPN app to send data to a third party (App Review 5.4): no analytics,
        // and with no tracker the hello tells our servers not to report its sessions either.
        options.TrackerFactories = [];
        options.AllowEndPointTracker = false;
        // A purchase here is under Apple's standard EULA, which our terms (Links.TermsOfUse) name as an
        // App Store copy's licence; without terms, the app links the EULA itself.
        options.Links = options.Links with {
            TermsOfUse = options.Links.TermsOfUse ??
                         new Uri("https://www.apple.com/legal/internet-services/itunes/dev/stdeula/")
        };
        // The premium tier stays as the product builds it, with neither a code box nor a web-purchase
        // link: App Review 3.1.1 forbids unlocking with a license key — a premium code is one by
        // Apple's reading — and 3.1.3 forbids steering a buyer to an outside shop, whatever an
        // operator's token offers (lifecycle §9). Website purchases arrive via sign-in and the
        // server-chosen code instead.
        // Sign in with Apple + StoreKit billing on the Portal backend. Null when PortalBaseUri is
        // absent from the embedded appsettings: the app then runs sign-in-less (fail-soft, the
        // same contract as Connect.Android.Google).
        options.AccountProvider = CreateAppAccountProvider(appConfigs, context);
#if TVOS
        // StoreKit has no in-app rating prompt on tvOS, and a TV is never a Mac.
        options.Transport = ClientTransportOptions.ForCurrentPlatform();
#else
        // Native in-app rating dialog; the product lets the server recommend a review (parity with
        // Connect.Android.Google's Google Play review wiring).
        options.UserReviewProvider = new AppStoreInAppUserReviewProvider();
        // State only the exception ForCurrentPlatform cannot see: "Designed for iPad" on Apple
        // Silicon runs the extension without the iOS jetsam cap, yet reports IsIOS() with no
        // Mac Catalyst marker. Only Foundation can tell it from a real device; everything else
        // stays the platform's own choice.
        options.Transport = NSProcessInfo.ProcessInfo.IsiOSApplicationOnMac
            ? ClientTransportOptions.NormalMemory
            : ClientTransportOptions.ForCurrentPlatform();
#endif
        // Log level: Information in production. To investigate, add the "/log:debug" debug command in
        // the UI (Debug Data 1) — the iOS diagnostics gates are computed from VhLogger.MinLogLevel, so
        // below-Information logging auto-enables them in the extension: vpn-ext.log carries the TcpStack
        // "+CONN/-CONN" and [VHQUIC] +CONN/-CONN/brake lines (EventIds "TcpStack"/"Quic") plus ext-mem.log.
        // The level alone: the log's other options keep AppOptions' defaults.
        options.LogServiceOptions.MinLogLevel = LogLevel.Information;
        // Update check via the App Store (parity with Connect.Android.Google's Google Play provider):
        // the provider looks up the released store version by bundle id and opens the App Store page
        // when an update is due. While Connect iOS is TestFlight-only the lookup finds no listing and
        // the check is a no-op; it starts working with the first App Store release. No update feed:
        // it describes downloadable packages, so naming one would make the UI offer a direct
        // download — the wrong install channel here, and an App Review problem.
        options.UpdaterOptions = new AppUpdaterOptions {
            UpdaterProvider = new AppStoreAppUpdaterProvider(options.AppVersion)
        };
        return options;
    }

    // Mirrors Connect.Android.Google's CreateAppAccountProvider, with the Apple pieces swapped in:
    // Sign in with Apple (email scope only — the no-name policy in APP_STORE_PRIVACY.md) as the
    // external identity, StoreKit 2 as the billing provider, the Portal as the account backend.
    private static IAccountProvider? CreateAppAccountProvider(ConnectAppConfigs appConfigs, AppOptionsContext context)
    {
        try {
            // no Portal configured — ship without account features rather than half-wired ones
            if (appConfigs.PortalBaseUri == null) {
                VhLogger.Instance.LogWarning("PortalBaseUri is not configured. Account features are disabled.");
                return null;
            }

            var appleAuthenticationProvider = new AppleAuthenticationProvider();
            var appStoreBillingProvider = new AppStoreBillingProvider();

            // a Debug build may reach a development portal's certificate
            var portalAuthenticationProvider = new PortalAuthenticationProvider(context.NoBackupStorage,
                appConfigs.PortalBaseUri, context.AppId, [appleAuthenticationProvider],
                ignoreSslVerification: AppConstants.IsDebugMode);

            // The portal owns the catalog: it maps each store product to the plan that redeems it, so a
            // product it does not map cannot become an entitlement — and cannot be sold here either.
            return new PortalAccountProvider(portalAuthenticationProvider, appStoreBillingProvider,
                portalBaseUrl: appConfigs.PortalBaseUri, packageName: context.AppId,
                ignoreSslVerification: AppConstants.IsDebugMode);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not create the account provider.");
            return null;
        }
    }
}
