using Android.Runtime;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Ads.AdMob.Android;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Android.Constants;
using VpnHood.AppLogic.App.Services.Ads;
using VpnHood.AppLogic.App.Services.Updaters;
using VpnHood.AppLogic.Stores.GalaxyStore;
using VpnHood.AppLogic.Portal;
using VpnHood.AppHosting.Avalonia.Android;
using VpnHood.AppUi.Avalonia.Classic;
using VpnHood.Core.Client.Devices.Android.Utils;
using VpnHood.Net.Toolkit.Logging;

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
    // store's own (AdMob serves Galaxy Store apps), and the website edition's sale - a typed code and the
    // portal's checkout in the browser. Samsung recommends its own in-app purchase and requires none
    // (distribution guide 1.1.10). The licence agreement keeps its default, on (AppOptions): Galaxy
    // Store's install takes no acceptance of ours, and its guide (3.1.2) wants the privacy policy shown
    // in the app. Galaxy Store's review, and its update: the check reads the version the store has for sale
    // and opens the app's store page, as its guide allows no update from outside the store (1.1.8) and no
    // download of an APK from inside the app (3.2.2); no feed is read, as a feed names downloadable packages.
    private static AppOptions CreateAppOptions(AppOptionsContext context, ConnectAppConfigs appConfigs)
    {
        var options = ConnectAppOptions.Create(context, appConfigs);
        // AdMob has no ads for a TV, as on Play: a TV shows the internal ad alone.
        var useAdMob = !AndroidUtils.IsTv();
        options.Premium = ConnectAppOptions.CreatePremium(allowImportAccessCode: true, isPurchaseUrlSupported: true);
        options.AccountProvider = CreateAppAccountProvider(appConfigs, context);
        options.UserReviewProvider = new GalaxyStoreInAppUserReviewProvider();
        options.UpdaterOptions = new AppUpdaterOptions {
            UpdaterProvider = new GalaxyStoreAppUpdaterProvider(options.AppVersion, context.AppId),
            // the Play build's policy: Galaxy Store's own update gets its chance first, and its page opens once
            // the app has seen the update for 3 days, as Play's screen comes
            PromptDelay = TimeSpan.FromDays(3)
        };
        options.AdProviderItems = CreateAppAdProviderItems(appConfigs, useAdMob);
        options.AdOptions = new AppAdOptions {
            PreloadAd = useAdMob,
            RejectAdBlocker = true,
            AllowedPrivateDnsProviders = ConnectAppOptions.AllowedPrivateDnsProviders,
            ConsentProvider = useAdMob ? new AdMobConsentProvider() : null
        };
        return options;
    }

    // AdMob's units are settings; where they name none, the head loads Google's test units and warns,
    // so a build without the private settings still has ads to test with. Galaxy Store allows no ads based
    // on user data without the person's yes (distribution guide 3.1.7), so they are non-personalized unless
    // the person has answered Google's consent form, which asks only where the law wants it.
    private static AppAdProviderItem[] CreateAppAdProviderItems(ConnectAppConfigs appConfigs, bool useAdMob)
    {
        var items = new List<AppAdProviderItem>();
        if (useAdMob) {
            items.Add(new AppAdProviderItem {
                AdProvider = AdMobInterstitialAdProvider.Create(appConfigs.AdMobSamsungInterstitialAdUnitId ??
                    UseAdMobTestAdUnit(nameof(appConfigs.AdMobSamsungInterstitialAdUnitId), AdMobTestAdUnitIds.Interstitial),
                    personalizationRequiresConsent: true),
                ExcludeCountryCodes = ["CN", "RU"],
                ProviderName = "AdMob"
            });

            items.Add(new AppAdProviderItem {
                AdProvider = AdMobRewardedAdProvider.Create(appConfigs.AdMobSamsungRewardedAdUnitId ??
                    UseAdMobTestAdUnit(nameof(appConfigs.AdMobSamsungRewardedAdUnitId), AdMobTestAdUnitIds.Rewarded),
                    personalizationRequiresConsent: true),
                ExcludeCountryCodes = ["CN", "RU"],
                ProviderName = "AdMob-Rewarded"
            });
        }

        // the internal ad: the still page the UI shows (the film is the Play head's alone)
        items.Add(new AppAdProviderItem {
            AdProvider = new InternalInAdProvider(),
            ProviderName = "InternalAd"
        });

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

            // No Google sign-in on this head: an Android OAuth client is bound to a package name and a
            // signing certificate, and this build shares neither with the Play build. The portal's own
            // password sign-in serves.
            var portalAuthenticationProvider = new PortalAuthenticationProvider(context.NoBackupStorage,
                appConfigs.PortalBaseUri, context.AppId, []);

            // the web-distribution store: plans priced by the portal, checkout in the browser
            var webBillingProvider = new PortalWebBillingProvider(appConfigs.PortalBaseUri, context.AppId);

            return new PortalAccountProvider(portalAuthenticationProvider, billingProvider: webBillingProvider,
                portalBaseUrl: appConfigs.PortalBaseUri, packageName: context.AppId);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not create AccountService.");
            return null;
        }
    }
}
