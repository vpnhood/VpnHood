using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.AppLogic.App;
using VpnHood.Core.Client.Abstractions;

namespace VpnHood.AppLogic.Test.Tests;

// docs/use-the-app-logic.md, the guide "Your own screens over the app's logic", is a copy of the Snippet regions here,
// made by pub/lib/Update-Snippets.ps1; the NuGet publish fails when a copy differs. Edit a region, then run the script.
// Compiled with the tests and never run: the app starts in a UI framework's host, which hands these to its platform.
// VpnHood.App.Samples' AppLogicSample.MauiForm runs the same calls.
internal static class AppLogicGuideExample
{
    internal static AppInitParams CreateInitParams(bool isDebugMode)
    {
        #region Snippet:AppLogicInit
        // who the app is and its options, which a UI framework's host hands its platform
        var initParams = new AppInitParams {
            AppId = "com.example.myvpn.android", // the base, then the platform and store
            AppName = "My VPN",
            AppVersion = new Version(1, 0, 0),
            StorageFolderName = "MyVpn", // the app's folder in the platform's place for app data
            AppOptionsFactory = context => new AppOptions(context, isDebugMode) {
                AppIdBase = "com.example.myvpn", // your domain reversed, then the app's name
                PackageTitle = "MyVpn",
                CompanyName = "Example Ltd",
                // a UI's logo and first-run consent, from its assets; your screens may skip them
                LogoAssetPath = "images/logo.png",
                PrivacyConsentAssetName = "privacy-consent",
                // VpnHood's test server: your app uses your own server's access key
                AccessKeys = [ClientOptions.TestAccessKey]
            }
        };
        #endregion

        return initParams;
    }

    internal static async Task ConnectOrDisconnect(VpnHoodApi api, CancellationToken cancellationToken)
    {
        #region Snippet:AppLogicConnect
        // the app's state, as every VpnHood UI reads it; the API raises no events,
        // so a screen reads it often
        var state = await api.App.GetState(cancellationToken);
        Console.WriteLine($"{state.ConnectionState}, last error: {state.LastError?.Message}");

        // Connect or Disconnect, whichever the state allows
        if (state.CanConnect)
            await api.App.Connect(vpnProfileId: null, serverLocation: null, ConnectPlanId.Normal,
                cancellationToken);
        else if (state.CanDisconnect)
            await api.App.Disconnect(cancellationToken);
        #endregion
    }

    // askThePerson stands for the app's own screen, which lists the location's options and returns the one picked
    internal static async Task ConnectWithAPlan(VpnHoodApi api,
        Func<ServerLocationOptions, CancellationToken, Task<ConnectPlanId>> askThePerson,
        CancellationToken cancellationToken)
    {
        #region Snippet:AppLogicConnectPlan
        // the location the person picked, with what its policy and this build allow there
        var state = await api.App.GetState(cancellationToken);
        var location = state.VpnProfile?.SelectedLocationInfo;

        // a trial or a rewarded ad on offer: your screen asks the person which way to
        // connect, as a rewarded ad is always their choice; otherwise an ordinary connection
        var planId = location?.Options.Prompt == true
            ? await askThePerson(location.Options, cancellationToken)
            : ConnectPlanId.Normal;

        await api.App.Connect(vpnProfileId: null, serverLocation: location?.ServerLocation,
            planId, cancellationToken);
        #endregion
    }
}
