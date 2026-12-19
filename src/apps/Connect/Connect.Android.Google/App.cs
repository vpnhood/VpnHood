using VpnHood.AppLogic.App.Utils;
using Android.Runtime;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Tracking.Firebase.Android;
using VpnHood.AppUi.Avalonia.Classic;
using VpnHood.AppLogic.Api.Accounts;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Abstractions.Billing;
using VpnHood.AppHosting.Avalonia.Android;
using VpnHood.AppLogic.Accounts.Google.Android;
using VpnHood.AppLogic.Ads.AdMob.Android;
using VpnHood.AppLogic.App.Android;
using VpnHood.AppLogic.App.Android.Constants;
using VpnHood.AppLogic.Stores.GooglePlay;
using VpnHood.AppLogic.Stores.GooglePlay.Billing;
using VpnHood.AppLogic.Portal;
using VpnHood.AppLogic.App.Services.Ads;
using VpnHood.AppLogic.App.Services.Updaters;
using VpnHood.Core.Client.Devices.Android;
using VpnHood.Core.Client.Devices.Android.Utils;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.App.Connect.Android.Google;

[Application(
    Label = AppConstants.AppName,
    Icon = AndroidAppConstants.Icon,
    Banner = AndroidAppConstants.Banner,
    NetworkSecurityConfig = AndroidAppConstants.NetworkSecurityConfig,
    SupportsRtl = AndroidAppConstants.SupportsRtl,
    Debuggable = AppConstants.IsDebugMode,
    AllowBackup = AndroidAppConstants.AllowBackup)]
// AdMob reads its application id from the manifest: the app's identity states it, as it states the
// app (VhAdMobApplicationId); the ad unit ids are settings (ConnectAppConfigs).
[MetaData("com.google.android.gms.ads.APPLICATION_ID", Value = AppConstants.AdMobApplicationId)]
// The Avalonia UI's Application: it starts the app from the params below, then the UI, which
// MainActivity shows.
public class App(IntPtr javaReference, JniHandleOwnership transfer)
    : AndroidAvaloniaApplication<ClassicAvaloniaApp>(javaReference, transfer)
{
    // Read at run time rather than as the constant, so a Release build's branches are not unreachable code.
    private static bool IsDebug => AppConstants.IsDebugMode;

    // Called by the platform only in the app's own process: never in the VPN service's or the tile's.
    protected override AppInitParams CreateInitParams()
    {
        return new AppInitParams {
            AppId = PackageName ?? throw new InvalidOperationException("The app has no package name."),
            AppName = AppConstants.AppName,
            AppVersion = Version.Parse(AppConstants.AppVersion),
            StorageFolderName = "VpnHoodConnect", // what every shipped build has used
            AppOptionsFactory = CreateAppOptions
        };
    }

    // The product's options, and Google Play's lines on top.
    private static AppOptions CreateAppOptions(AppOptionsContext context)
    {
        var appConfigs = ConnectAppConfigs.Load(typeof(App).Assembly);
        var options = ConnectAppOptions.Create(context, appConfigs);
        // AdMob has no ads for a TV - Google's own test units answer No fill there - and neither its
        // rewarded ad nor its consent form is made for a remote, so a TV shows the internal ad alone.
        var useAdMob = !AndroidUtils.IsTv();
        // The store already took this acceptance at install - see AppOptions.
        options.IsLicenseAgreementRequired = false;
        options.UserReviewProvider = new GooglePlayInAppUserReviewProvider();
        options.AccountProvider = CreateAppAccountProvider(appConfigs, context);
        options.AdProviderItems = CreateAppAdProviderItems(appConfigs, useAdMob);
        options.TrackerFactories = [new FirebaseAnalyticsTrackerFactory()];
        // Nothing forbids a typed code on this channel (App Review 3.1.1 binds the App Store head
        // only). The outside shop stays off: Play forbids steering a buyer to one, so no operator
        // token may raise a web-purchase link in this build.
        options.Premium = ConnectAppOptions.CreatePremium(allowImportAccessCode: true, isPurchaseUrlSupported: false);
        options.AdOptions = new AppAdOptions {
            PreloadAd = useAdMob,
            RejectAdBlocker = true,
            AllowedPrivateDnsProviders = ConnectAppOptions.AllowedPrivateDnsProviders,
            ConsentProvider = useAdMob ? new AdMobConsentProvider() : null
        };
        options.UpdaterOptions = new AppUpdaterOptions {
            UpdateInfoUrl = appConfigs.GetUpdateInfoUrl(AppConstants.PackageTitle, "android"),
            UpdaterProvider = new GooglePlayAppUpdaterProvider(),
            // Play's own update gets its chance first: its screen comes once this phone's Play has
            // known the update for 3 days, counted by Play itself
            PromptDelay = TimeSpan.FromDays(3)
        };
        return options;
    }

    public override void OnCreate()
    {
        // Init Firebase Analytics as a singleton as soon as possible, but not in the tile process: it
        // never reports anything, and FirebaseInitProvider runs only in the default process, so this
        // call would be the whole Firebase start-up cost inside the tile's executing-service window
        // (Play ANR group "Executing service …QuickLaunchTileService"), nor in the VPN service's, where
        // it comes below.
        if (!FirebaseAnalyticsTracker.IsInit &&
            !QuickLaunchTileService.IsTileProcess && !AndroidDevice.IsVpnServiceProcess)
            InitFirebase();

        // the app, then the UI
        base.OnCreate();

        // What gives Crashlytics crash reporting in the VPN service's process too, on a background thread: on
        // the main one the VPN service would come up only after it
        if (AndroidDevice.IsVpnServiceProcess)
            _ = Task.Run(InitFirebase);

        // the native crashes since the last start, which Crashlytics cannot catch itself
        if (AndroidDevice.IsMainProcess)
            _ = Task.Run(NativeCrashReporter.Report);
    }

    private static void InitFirebase()
    {
        FirebaseAnalyticsTracker.Init();

        // A Debug build runs Firebase as Release does, so what Firebase brings shows in Debug too,
        // but makes no tracker to apply the switch: it is turned off here, and the manifest's flags
        // cover a fresh install (Properties/AssemblyInfo.cs).
        if (IsDebug)
            FirebaseAnalyticsTracker.Instance.IsEnabled = false;
    }

    // AdMob's units are settings; where they name none, the head loads Google's test units and warns,
    // so a build without the private settings still has ads to test with.
    private static AppAdProviderItem[] CreateAppAdProviderItems(ConnectAppConfigs appConfigs, bool useAdMob)
    {
        var items = new List<AppAdProviderItem>();

        if (useAdMob) {
            // interstitial
            items.Add(new AppAdProviderItem {
                AdProvider = AdMobInterstitialAdProvider.Create(appConfigs.AdMobGoogleInterstitialAdUnitId ??
                    UseAdMobTestAdUnit(nameof(appConfigs.AdMobGoogleInterstitialAdUnitId), AdMobTestAdUnitIds.Interstitial)),
                ExcludeCountryCodes = ["CN", "RU"],
                ProviderName = "AdMob"
            });

            // rewarded ad
            items.Add(new AppAdProviderItem {
                AdProvider = AdMobRewardedAdProvider.Create(appConfigs.AdMobGoogleRewardedAdUnitId ??
                    UseAdMobTestAdUnit(nameof(appConfigs.AdMobGoogleRewardedAdUnitId), AdMobTestAdUnitIds.Rewarded)),
                ExcludeCountryCodes = ["CN", "RU"],
                ProviderName = "AdMob-Rewarded"
            });
        }

        // the internal ad: CONNECT's film where the build packed it, else the still page the UI shows
        items.Add(new AppAdProviderItem {
            AdProvider = InternalVideoAdProvider.IsPacked() ? new InternalVideoAdProvider() : new InternalInAdProvider(),
            ProviderName = "InternalAd"
        });


        /*var initializeTimeout = TimeSpan.FromSeconds(5);
        if (InMobiAdProvider.IsAndroidVersionSupported)
            items.Add(new AppAdProviderItem {
                AdProvider = InMobiAdProvider.Create(
                    appConfigs.InmobiAccountId, appConfigs.InmobiPlacementId, initializeTimeout, AppConstants.IsDebugMode),
                ExcludeCountryCodes = ["CN", "RU"],
                ProviderName = "InMobi"
            });*/

        //if (ChartboostAdProvider.IsAndroidVersionSupported)
        //    items.Add(new AppAdProviderItem {
        //        AdProvider = ChartboostAdProvider.Create(appConfigs.ChartboostAppId, appConfigs.ChartboostAppSignature,
        //            appConfigs.ChartboostAdLocation, initializeTimeout),
        //        ExcludeCountryCodes = ["IR", "CN"],
        //        ProviderName = "Chartboost"
        //    });

        return [.. items];
    }

    // a unit the settings do not name: its test one, with a warning that names the setting
    private static string UseAdMobTestAdUnit(string settingName, string testAdUnitId)
    {
        VhLogger.Instance.LogWarning("{SettingName} is not set; AdMob shows Google's test ads.", settingName);
        return testAdUnitId;
    }

    private static IAccountProvider? CreateAppAccountProvider(ConnectAppConfigs appConfigs, AppOptionsContext context)
    {
        try {
            // no Portal configured — ship without account features rather than half-wired ones
            if (appConfigs.PortalBaseUri == null) {
                VhLogger.Instance.LogWarning("PortalBaseUri is not configured. Account features are disabled.");
                return null;
            }

            var googleSignInClientId = appConfigs.GoogleSignInClientId ??
                                       throw new InvalidOperationException("GoogleSignInClientId is not configured.");
            var authenticationExternalProvider = new GoogleAuthenticationProvider(googleSignInClientId);
            var googlePlayBillingProvider = TryCreateBillingClient();

            // a Debug build may reach a development portal's certificate
            var portalAuthenticationProvider = new PortalAuthenticationProvider(context.NoBackupStorage,
                appConfigs.PortalBaseUri, context.AppId, [authenticationExternalProvider],
                restoreCredentialProvider: new GoogleRestoreCredentialProvider(),
                ignoreSslVerification: AppConstants.IsDebugMode);

            // The portal owns the catalog: it maps each store product to the plan that redeems it, so a
            // product it does not map cannot become an entitlement — and cannot be sold here either.
            return new PortalAccountProvider(portalAuthenticationProvider, googlePlayBillingProvider,
                portalBaseUrl: appConfigs.PortalBaseUri, packageName: context.AppId,
                ignoreSslVerification: AppConstants.IsDebugMode);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not create AccountService.");
            return null;
        }
    }

    private static IBillingProvider? TryCreateBillingClient()
    {
        try {
            return new GooglePlayBillingProvider();
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not create GooglePlayBillingProvider.");
            return null;
        }
    }
}