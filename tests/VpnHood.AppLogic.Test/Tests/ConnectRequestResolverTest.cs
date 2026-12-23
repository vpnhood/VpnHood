using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Connections;
using VpnHood.Net.Toolkit.Storages;
using ClientPolicy = VpnHood.Core.Common.Tokens.ClientPolicy;
using ConnectPlanId = VpnHood.AppLogic.Api.App.ConnectPlanId;

namespace VpnHood.AppLogic.Test.Tests;

// What a connect asks for: its options, and what they leave out; for a diagnose, the last connect to the server again.
[TestClass]
public class ConnectRequestResolverTest : TestAppBase
{
    private const string FreeLocation = "US/California";
    private const string PremiumLocation = "FR/Paris";

    [TestMethod]
    public async Task A_connect_takes_its_options_and_the_selected_location_where_they_name_none()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var profileInfo = ImportProfile(app);
        var persistState = CreatePersistState();
        var resolver = new ConnectRequestResolver(persistState);

        // a failed trial, which only a diagnose repeats
        persistState.LastConnect = CreateLastConnect(profileInfo.VpnProfileId, ConnectPlanId.PremiumByTrial, false);
        var byDefault = CreateRequest(profileInfo.VpnProfileId, ConnectPlanId.Normal,
            profileInfo.SelectedLocationInfo?.ServerLocation);

        Assert.IsNotNull(byDefault.ServerLocation);
        Assert.AreEqual(byDefault, resolver.Resolve(new ConnectOptions(), profileInfo));

        var connectOptions = new ConnectOptions {
            ServerLocation = PremiumLocation,
            PlanId = ConnectPlanId.PremiumByRewardedAd
        };

        Assert.AreEqual(CreateRequest(profileInfo.VpnProfileId, ConnectPlanId.PremiumByRewardedAd, PremiumLocation),
            resolver.Resolve(connectOptions, profileInfo));
    }

    // Every plan again as it was, but a free connection that an ad paid for: that ad is spent once it came up, so the
    // ordinary plan takes its place where the location has one, 0 for no limit
    [TestMethod]
    [DataRow(ConnectPlanId.Normal, true, 60, ConnectPlanId.Normal)]
    [DataRow(ConnectPlanId.PremiumByTrial, false, 60, ConnectPlanId.PremiumByTrial)]
    [DataRow(ConnectPlanId.PremiumByTrial, true, 60, ConnectPlanId.PremiumByTrial)]
    [DataRow(ConnectPlanId.PremiumByRewardedAd, false, 60, ConnectPlanId.PremiumByRewardedAd)]
    [DataRow(ConnectPlanId.PremiumByRewardedAd, true, 60, ConnectPlanId.PremiumByRewardedAd)]
    [DataRow(ConnectPlanId.NormalByRewardedAd, false, 60, ConnectPlanId.NormalByRewardedAd)]
    [DataRow(ConnectPlanId.NormalByRewardedAd, true, 60, ConnectPlanId.Normal)]
    [DataRow(ConnectPlanId.NormalByRewardedAd, true, 0, ConnectPlanId.Normal)]
    [DataRow(ConnectPlanId.NormalByRewardedAd, true, null, ConnectPlanId.NormalByRewardedAd)]
    public async Task A_diagnose_repeats_the_last_connect(ConnectPlanId planId, bool hasConnected, int? normalMinutes,
        ConnectPlanId expected)
    {
        await using var app = TestAppHelper.CreateClientApp();
        var profileInfo = ImportProfile(app, normalMinutes);
        var persistState = CreatePersistState();
        persistState.LastConnect = CreateLastConnect(profileInfo.VpnProfileId, planId, hasConnected);
        Assert.AreNotEqual(FreeLocation, profileInfo.SelectedLocationInfo?.ServerLocation);

        var request = new ConnectRequestResolver(persistState)
            .Resolve(new ConnectOptions { IsDiagnose = true }, profileInfo);

        Assert.AreEqual(CreateRequest(profileInfo.VpnProfileId, expected, FreeLocation), request);
    }

    // the server says what is wrong with it, where another connect would hide it
    [TestMethod]
    public async Task A_diagnose_repeats_a_location_the_server_no_longer_lists()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var profileInfo = ImportProfile(app);
        var persistState = CreatePersistState();
        var goneRequest = CreateRequest(profileInfo.VpnProfileId, ConnectPlanId.NormalByRewardedAd, "DE/Berlin");
        persistState.LastConnect = new LastConnect { Request = goneRequest, HasConnected = true };

        Assert.AreEqual(goneRequest, new ConnectRequestResolver(persistState)
            .Resolve(new ConnectOptions { IsDiagnose = true }, profileInfo));
    }

    [TestMethod]
    public async Task A_diagnose_with_nothing_to_repeat_is_an_ordinary_connect()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var profileInfo = ImportProfile(app);
        var persistState = CreatePersistState();
        var resolver = new ConnectRequestResolver(persistState);
        var ordinary = CreateRequest(profileInfo.VpnProfileId, ConnectPlanId.Normal,
            profileInfo.SelectedLocationInfo?.ServerLocation);

        Assert.AreEqual(ordinary, resolver.Resolve(new ConnectOptions { IsDiagnose = true }, profileInfo));

        // the last connect was to another server
        persistState.LastConnect = CreateLastConnect(Guid.CreateVersion7(), ConnectPlanId.PremiumByTrial, false);
        Assert.AreEqual(ordinary, resolver.Resolve(new ConnectOptions { IsDiagnose = true }, profileInfo));
    }

    private static LastConnect CreateLastConnect(Guid vpnProfileId, ConnectPlanId planId, bool hasConnected)
    {
        return new LastConnect {
            Request = CreateRequest(vpnProfileId, planId, FreeLocation),
            HasConnected = hasConnected
        };
    }

    private static ConnectRequest CreateRequest(Guid vpnProfileId, ConnectPlanId planId, string? serverLocation)
    {
        return new ConnectRequest { VpnProfileId = vpnProfileId, ServerLocation = serverLocation, PlanId = planId };
    }

    private static VpnProfileInfo ImportProfile(VpnHoodApp app, int? normalMinutes = 60)
    {
        app.UpdateClientCountry("US");
        var token = TestAppHelper.CreateOfflineToken();
        token.IsPublic = true;
        token.ServerToken.ServerLocations = [FreeLocation, $"{PremiumLocation} [#premium]"];
        token.ClientPolicies = [
            new ClientPolicy {
                ClientCountries = ["*"],
                Normal = normalMinutes,
                NormalByRewardedAd = 180,
                PremiumByTrial = 10,
                PremiumByRewardedAd = 60
            }
        ];

        return app.VpnProfileService.GetInfo(app.VpnProfileService.ImportAccessKey(token.ToAccessKey()).VpnProfileId);
    }

    // the app's persisted state, in a folder of the test's own
    private AppPersistState CreatePersistState()
    {
        var folderPath = Path.Combine(TestAppHelper.WorkingPath, "AppPersistState_" + Guid.CreateVersion7());
        return AppPersistState.Load(new Storage(new FileSystemStorageProvider(), folderPath));
    }
}
