using VpnHood.AppLogic.Api.Premium;
using VpnHood.AppLogic.Api.WebHost;
using System.Drawing;
using VpnHood.AppLogic.Abstractions.Ads;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Services.Ads;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Tracking;
using VpnHood.Net.Toolkit.Assets;

namespace VpnHood.App.Connect;

// What every head of VpnHood Connect says the same way: the product's own word in the UI - its
// logo, consent summary and look - its settings (ConnectAppConfigs), the web host's port,
// the premium tier it sells, and the three files the asset packages place with every head, named
// from the packaged files the platform hands over (AppOptionsContext.PackagedAssetProvider). A head
// adds its channel's lines on top - its updater, its store's billing, sign-in and review, what its
// store permits a buyer - and the platform fills its own defaults after it. An asset this does not
// name is off: nothing fills one in later.
public static class ConnectAppOptions
{
    // One built-in key and no way to add another, so there is no profile to name. A constant, since
    // the desktop commands need it before any app exists (DesktopInitParams).
    public const bool IsAddAccessKeySupported = false;

    // The video of CONNECT's own ad, where a head packs it from the Connect repo's promotions
    // (InternalInAdProvider.VideoAssetPath). It is nearly square, so its own background fills the rest of a phone's
    // screen and reads as the video's; a new video may need a new colour
    public const string InternalAdVideoAssetPath = "ads/internal-ad.mp4";
    public static readonly Color InternalAdVideoBackgroundColor = Color.FromArgb(0x1A, 0x16, 0x34);

    public static AppOptions Create(AppOptionsContext context, ConnectAppConfigs appConfigs)
    {
        var packagedAssetProvider = context.PackagedAssetProvider;
        // the built-in key, from the build's secret; a Debug build without one starts with the
        // engine's sample
        var defaultAccessKey = appConfigs.DefaultAccessKey ??
                               // ReSharper disable once HeuristicUnreachableCode
                               (AppConstants.IsDebugMode ? ClientOptions.TestAccessKey : null);
        return new AppOptions(context, AppConstants.IsDebugMode) {
            AppIdBase = AppConstants.AppIdBase,
            PackageTitle = AppConstants.PackageTitle,
            CompanyName = AppConstants.CompanyName,
            LogoAssetPath = "images/logo-connect.png",
            PrivacyConsentAssetName = "privacy-consent-connect",
            Links = appConfigs.Links,
            ShowPoweredBy = appConfigs.ShowPoweredBy,
            PoweredByText = appConfigs.PoweredByText,
            CustomData = appConfigs.CustomData,
            UiTheme = appConfigs.UiTheme,
            // an empty key would not parse
            AccessKeys = string.IsNullOrEmpty(defaultAccessKey) ? [] : [defaultAccessKey],
            IsAddAccessKeySupported = IsAddAccessKeySupported,
            AllowRecommendUserReviewByServer = true,
            Premium = CreatePremium(allowImportAccessCode: false, isPurchaseUrlSupported: false),
            TrackerFactories = [new Ga4TrackerFactory { MeasurementId = appConfigs.Ga4MeasurementId }],
            RemoteSettingsUrl = appConfigs.RemoteSettingsUrl,
            AllowEndPointTracker = appConfigs.AllowEndPointTracker,
            AllowEndPointStrategy = appConfigs.AllowEndPointStrategy,
            WebHostPort = appConfigs.WebHostPort,
            IpLocationZipAsset = new Asset(packagedAssetProvider, "iplocations/IpLocations.zip"),
            UiZipAssets = [new Asset(packagedAssetProvider, "assets/ui.zip")],
            // the page a paired phone opens: this same UI, as its browser build
            WebRootZipAsset = new Asset(packagedAssetProvider, "assets/web-root.zip"),
            WebHostFactory = new VpnHoodAppWebHostFactory()
        };
    }

    // The ads of the store builds that have any, in the order they take turns: AdMob's, by the units of that store's own
    // AdMob app, where AdMob serves, and CONNECT's own ad, with its video where the build packed it
    public static IReadOnlyList<AppAdProviderItem> CreateAdProviderItems(IAdProvider adMobInterstitialAdProvider,
        IAdProvider adMobRewardedAdProvider)
    {
        return [
            new AppAdProviderItem {
                AdProvider = adMobInterstitialAdProvider,
                ExcludeCountryCodes = ["CN", "RU"],
                ProviderName = "AdMob"
            },
            new AppAdProviderItem {
                AdProvider = adMobRewardedAdProvider,
                ExcludeCountryCodes = ["CN", "RU"],
                ProviderName = "AdMob-Rewarded"
            },
            new AppAdProviderItem {
                AdProvider = new InternalInAdProvider {
                    VideoAssetPath = InternalAdVideoAssetPath,
                    VideoBackgroundColor = InternalAdVideoBackgroundColor
                },
                ProviderName = "InternalAd"
            }
        ];
    }

    // Those builds' terms for them: no free connect past an ad blocker, and the network's own consent form
    public static AppAdOptions CreateAdOptions(IAdConsentProvider consentProvider)
    {
        return new AppAdOptions {
            PreloadAd = true,
            RejectAdBlocker = true,
            AllowedPrivateDnsProviders = AppAdOptions.NonAdBlockingDnsProviders,
            ConsentProvider = consentProvider
        };
    }

    // The tier every Connect build sells, with the two things only a channel may allow a buyer:
    // typing a premium code in, and buying in an outside shop. Create leaves both off, which is what
    // the App Store requires; a head whose channel permits one replaces the tier with this
    // (AppPremiumOptions says why each is off by default).
    public static AppPremiumOptions CreatePremium(bool allowImportAccessCode, bool isPurchaseUrlSupported)
    {
        return new AppPremiumOptions {
            Features = ConnectAppResources.PremiumFeatures,
            AllowImportAccessCode = allowImportAccessCode,
            IsPurchaseUrlSupported = isPurchaseUrlSupported
        };
    }
}
