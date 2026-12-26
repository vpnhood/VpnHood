using Android.Runtime;
using VpnHood.AppLogic.Tracking.Firebase.Android;
using VpnHood.AppUi.Avalonia.Classic;
using VpnHood.AppLogic.App;
using VpnHood.AppHosting.Avalonia.Android;
using VpnHood.AppLogic.Accounts.Google.Android;
using VpnHood.AppLogic.Accounts.Web.Android;
using VpnHood.AppLogic.Ads.AdMob.Android;
using VpnHood.AppLogic.App.Android.Constants;
using VpnHood.AppLogic.Stores.GooglePlay;
using VpnHood.AppLogic.Stores.GooglePlay.Billing;
using VpnHood.AppLogic.Portal;
using VpnHood.AppLogic.App.Services.Updaters;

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
        options.UserReviewProvider = new GooglePlayInAppUserReviewProvider();
        // Sign-in with Google and Play's billing, the portal behind both
        options.AccountProvider = PortalAccountProvider.Create(new PortalAccountOptions {
            PortalBaseUrl = appConfigs.PortalBaseUri,
            PackageName = context.AppId,
            Storage = context.NoBackupStorage,
            AuthenticationExternalProviders = [
                new GoogleAuthenticationProvider(appConfigs.GoogleSignInClientId),
                new AndroidWebAuthenticationProvider() // the portal's own page, once it has one
            ],
            RestoreCredentialProvider = new GoogleRestoreCredentialProvider(),
            BillingProvider = new GooglePlayBillingProvider(),
            IgnoreSslVerification = AppConstants.IsDebugMode // a development portal's certificate
        });
        options.TrackerFactories = [new FirebaseAnalyticsTrackerFactory()];
        // Nothing forbids a typed code on this channel (App Review 3.1.1 binds the App Store head
        // only). The outside shop stays off: Play forbids steering a buyer to one, so no operator
        // token may raise a web-purchase link in this build.
        options.Premium = ConnectAppOptions.CreatePremium(allowImportAccessCode: true, isPurchaseUrlSupported: false);
        options.AdOptions = ConnectAppOptions.CreateAdOptions(new AdMobConsentProvider());
        options.AdProviderItems = ConnectAppOptions.CreateAdProviderItems(
            AdMobInterstitialAdProvider.Create(appConfigs.AdMobGoogleInterstitialAdUnitId),
            AdMobRewardedAdProvider.Create(appConfigs.AdMobGoogleRewardedAdUnitId));
        options.UpdaterOptions = new AppUpdaterOptions {
            UpdateInfoUrl = appConfigs.GetUpdateInfoUrl(AppConstants.PackageTitle, "android"),
            UpdaterProvider = new GooglePlayAppUpdaterProvider(),
            // Play's own update gets its chance first: its screen comes once this phone's Play has
            // known the update for 3 days, counted by Play itself
            PromptDelay = TimeSpan.FromDays(3)
        };
        return options;
    }
}