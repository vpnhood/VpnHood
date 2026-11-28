using Android.Runtime;
using VpnHood.AppLogic.App;
using VpnHood.AppUi.Avalonia.Classic;
using VpnHood.AppHosting.Avalonia.Android;
using VpnHood.AppLogic.App.Android.Constants;
using VpnHood.AppLogic.App.Services.Updaters;
using VpnHood.AppLogic.Stores.GalaxyStore;

namespace VpnHood.App.Client.Android.Samsung;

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
        return new AppInitParams {
            AppId = PackageName ?? throw new InvalidOperationException("The app has no package name."),
            AppName = AppConstants.AppName,
            AppVersion = Version.Parse(AppConstants.AppVersion),
            StorageFolderName = "VpnHood", // what every shipped build has used
            AppOptionsFactory = CreateAppOptions
        };
    }

    // The product's options, and Galaxy Store's lines on top. The licence agreement keeps its default, on
    // (AppOptions): Galaxy Store's install takes no acceptance of ours, and its distribution guide (3.1.2)
    // wants the privacy policy shown in the app. Galaxy Store's review, and its update: the check reads the
    // version the store has for sale and opens the app's store page, as its guide allows no update from
    // outside the store (1.1.8); no feed is read, as a feed names downloadable packages.
    private static AppOptions CreateAppOptions(AppOptionsContext context)
    {
        var options = ClientAppOptions.Create(context, ClientAppConfigs.Load());
        options.UserReviewProvider = new GalaxyStoreInAppUserReviewProvider();
        options.UpdaterOptions = new AppUpdaterOptions {
            UpdaterProvider = new GalaxyStoreAppUpdaterProvider(options.AppVersion, context.AppId),
            // the Play build's policy: Galaxy Store's own update gets its chance first, and its page opens once
            // the app has seen the update for 3 days, as Play's screen comes
            PromptDelay = TimeSpan.FromDays(3)
        };
        return options;
    }
}