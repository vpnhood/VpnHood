using System.Reflection;
using VpnHood.AppLogic.App.Utils;

namespace VpnHood.App.Connect;

// Connect's settings: what its private appsettings can say (AppConfigs), which this project embeds
// once for every head, and Connect's own keys - the portal and its sign-in, the ad networks' ids.
// A head reads the ones it uses; none has a value in code.
public class ConnectAppConfigs : AppConfigs
{
    public Uri? PortalBaseUri { get; set; }
    public string? GoogleSignInClientId { get; set; }
    // AdMob's units, per store: each store's head has an AdMob app of its own, which AdMob links to that
    // store's listing by its package
    public string? AdMobGoogleInterstitialAdUnitId { get; set; }
    public string? AdMobGoogleRewardedAdUnitId { get; set; }
    public string? AdMobSamsungInterstitialAdUnitId { get; set; }
    public string? AdMobSamsungRewardedAdUnitId { get; set; }
    public string? ChartboostAppId { get; set; }
    public string? ChartboostAppSignature { get; set; }
    public string? ChartboostAdLocation { get; set; }
    public string? InmobiAccountId { get; set; }
    public string? InmobiPlacementId { get; set; }

    // Connect's settings, with the built-in key a head embeds as access_key_default.txt in place of
    // the one the appsettings name. The key is the head's own file, from a secret: only the
    // ad-supported builds, Play's and Galaxy Store's, take the ad key.
    public static ConnectAppConfigs Load(Assembly headAssembly)
    {
        var appConfigs = AppConfigsLoader.Load<ConnectAppConfigs>();
        var accessKey = AppConfigsLoader.ReadResourceText(headAssembly, "access_key_default.txt");
        if (!string.IsNullOrWhiteSpace(accessKey))
            appConfigs.DefaultAccessKey = accessKey.Trim();

        return appConfigs;
    }
}
