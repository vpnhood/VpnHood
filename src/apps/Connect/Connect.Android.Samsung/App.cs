using Android.Runtime;
using VpnHood.AppLogic.Tracking.Firebase.Android;
using VpnHood.AppLogic.Accounts.Google.Android;
using VpnHood.AppLogic.Accounts.Web.Android;
using VpnHood.AppLogic.Ads.AdMob.Android;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Android.Constants;
using VpnHood.AppLogic.App.Services.Updaters;
using VpnHood.AppLogic.Stores.GalaxyStore;
using VpnHood.AppLogic.Stores.GalaxyStore.Billing;
using VpnHood.AppLogic.Portal;
using VpnHood.AppHosting.Avalonia.Android;
using VpnHood.AppUi.Avalonia.Classic;

namespace VpnHood.App.Connect.Android.Samsung;

[Application(
    Label = AppConstants.AppName,
    Icon = AndroidAppConstants.Icon,
    Banner = AndroidAppConstants.Banner,
    NetworkSecurityConfig = AndroidAppConstants.NetworkSecurityConfig,
    SupportsRtl = AndroidAppConstants.SupportsRtl,
    AllowBackup = AndroidAppConstants.AllowBackup)]
// AdMob reads its application id from the manifest: this head's own AdMob app, linked to the Galaxy Store
// listing (VhAdMobApplicationId in the project); the ad unit ids are settings (ConnectAppConfigs).
[MetaData("com.google.android.gms.ads.APPLICATION_ID", Value = AppConstants.AdMobApplicationId)]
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
            StorageFolderName = "VpnHoodConnect", // what every CONNECT build uses
            AppOptionsFactory = context => CreateAppOptions(context, appConfigs)
        };
    }

    // The product's options, and Galaxy Store's lines on top: Play's ads, through an AdMob app of this
    // store's own (AdMob serves Galaxy Store apps), and Play's sale - the store's own checkout, Samsung IAP
    // here, beside a typed code (owner, 2026-12-01: "same as the Google Play"; Samsung recommends its in-app
    // purchase, distribution guide 1.1.10). The licence agreement keeps its default, on (AppOptions): Galaxy
    // Store's install takes no acceptance of ours, and its guide (3.1.2) wants the privacy policy shown
    // in the app. Galaxy Store's review, and its update: the check reads the version the store has for sale
    // and opens the app's store page, as its guide allows no update from outside the store (1.1.8) and no
    // download of an APK from inside the app (3.2.2); no feed is read, as a feed names downloadable packages.
    private static AppOptions CreateAppOptions(AppOptionsContext context, ConnectAppConfigs appConfigs)
    {
        var options = ConnectAppOptions.Create(context, appConfigs);
        options.Premium = ConnectAppOptions.CreatePremium(allowImportAccessCode: true, isPurchaseUrlSupported: false);
        // Sign-in with Google, as on Play: Google knows this package by an Android OAuth client of its own, for
        // its package and signing key, beside Play's, so the token is for the same web client the portal checks.
        // Samsung IAP's test payments are a Debug build's alone, which Samsung allows only while the app is
        // Registering or Updating in Seller Portal
        options.AccountProvider = PortalAccountProvider.Create(new PortalAccountOptions {
            PortalBaseUrl = appConfigs.PortalBaseUri,
            PackageName = context.AppId,
            Storage = context.NoBackupStorage,
            AuthenticationExternalProviders = [
                new GoogleAuthenticationProvider(appConfigs.GoogleSignInClientId),
                new AndroidWebAuthenticationProvider() // the portal's own page, once it has one
            ],
            RestoreCredentialProvider = new GoogleRestoreCredentialProvider(),
            BillingProvider = new GalaxyStoreBillingProvider(isTestMode: AppConstants.IsDebugMode),
            IgnoreSslVerification = AppConstants.IsDebugMode // a development portal's certificate
        });
        options.UserReviewProvider = new GalaxyStoreInAppUserReviewProvider();
        options.UpdaterOptions = new AppUpdaterOptions {
            UpdaterProvider = new GalaxyStoreAppUpdaterProvider(options.AppVersion, context.AppId),
            // the Play build's policy: Galaxy Store's own update gets its chance first, and its page opens once
            // the app has seen the update for 3 days, as Play's screen comes
            PromptDelay = TimeSpan.FromDays(3)
        };
        options.AdOptions = ConnectAppOptions.CreateAdOptions(new AdMobConsentProvider());
        // Galaxy Store allows no ads based on user data without the person's yes (distribution guide 3.1.7), so
        // they are non-personalized unless the person has answered Google's consent form, which asks only where
        // the law wants it
        options.AdProviderItems = ConnectAppOptions.CreateAdProviderItems(
            AdMobInterstitialAdProvider.Create(appConfigs.AdMobSamsungInterstitialAdUnitId,
                personalizationRequiresConsent: true),
            AdMobRewardedAdProvider.Create(appConfigs.AdMobSamsungRewardedAdUnitId,
                personalizationRequiresConsent: true));
        // usage data and crash reports to Firebase, as on Play, while the person shares usage data
        options.TrackerFactories = [new FirebaseAnalyticsTrackerFactory()];
        return options;
    }
}
