using System.Net;
using System.Text.Json;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.Settings;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Connections;
using VpnHood.AppLogic.App.DtoConverters;
using VpnHood.AppLogic.App.Premium;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Net.Toolkit.Net;

namespace VpnHood.AppLogic.Test.Tests;

// The options a connect starts the VPN service with and those a reconfigure makes again come from one build, from the
// settings, the plan and the engine; only the connect's own plan and always on's mark tell them apart.
[TestClass]
public class VpnServiceOptionsBuilderTest : TestAppBase
{
    private const string ServerUserAgent = "VpnHoodTest/1.0 (server)";

    [TestMethod]
    public async Task The_connect_and_the_reconfigure_build_the_same_options_but_the_connects_own()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var vpnProfile = app.VpnProfileService.ImportAccessKey(TestAppHelper.CreateOfflineToken().ToAccessKey());
        var profileInfo = app.VpnProfileService.GetInfo(vpnProfile.VpnProfileId);
        var builder = CreateBuilder(app, isPremium: true);

        var connectOptions = await builder.BuildForConnect(profileInfo, vpnProfile.Token, serverLocation: "US",
            accessCode: null, ConnectPlanId.NormalByRewardedAd, isAlwaysOn: true, TestCt);

        var reconfigureOptions = await builder.BuildForReconfigure(profileInfo, vpnProfile.Token,
            serverLocation: "US", accessCode: null, TestCt);

        // the connect's own, which the saved options keep through a reconfigure
        Assert.AreEqual(ConnectPlanId.NormalByRewardedAd.ToEngine(), connectOptions.ClientOptions.PlanId);
        Assert.IsTrue(connectOptions.ClientOptions.IsAlwaysOn);
        Assert.AreEqual(ConnectPlanId.Normal.ToEngine(), reconfigureOptions.ClientOptions.PlanId);
        Assert.IsFalse(reconfigureOptions.ClientOptions.IsAlwaysOn);

        // and the rest is one build's
        reconfigureOptions.ClientOptions.PlanId = connectOptions.ClientOptions.PlanId;
        reconfigureOptions.ClientOptions.IsAlwaysOn = connectOptions.ClientOptions.IsAlwaysOn;
        Assert.AreEqual(JsonSerializer.Serialize(connectOptions), JsonSerializer.Serialize(reconfigureOptions));
    }

    [TestMethod]
    public async Task What_the_plan_or_the_engine_does_not_give_stays_out_of_the_options()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var vpnProfile = app.VpnProfileService.ImportAccessKey(TestAppHelper.CreateOfflineToken().ToAccessKey());
        var profileInfo = app.VpnProfileService.GetInfo(vpnProfile.VpnProfileId);
        IPAddress[] dnsServers = [IPAddress.Parse("9.9.9.9")];
        app.UserSettings.DnsMode = DnsMode.AdapterDns;
        app.UserSettings.DnsServers = dnsServers;
        app.UserSettings.SplitTunneling.UseIpViaDevice = true;
        app.SettingsService.SplitIpViaDeviceSettings.Includes = "10.20.30.0/24";

        // premium: the custom DNS, the device's split list and always on; the server and the trackers each get their
        // own user agent
        var premium = await CreateBuilder(app, isPremium: true).BuildForReconfigure(profileInfo, vpnProfile.Token,
            serverLocation: null, accessCode: null, TestCt);

        CollectionAssert.AreEqual(dnsServers, premium.ClientOptions.DnsServers);
        Assert.AreEqual("10.20.30.0-10.20.30.255", string.Join(",", premium.ClientOptions.IncludeIpRangesByDevice));
        Assert.IsTrue(premium.ClientOptions.AllowAlwaysOn);
        Assert.AreEqual(ServerUserAgent, premium.ClientOptions.UserAgent);
        Assert.AreEqual(app.AppServices.TrackerService.UserAgent, premium.ClientOptions.TrackerUserAgent);

        // free: none of them
        var free = await CreateBuilder(app, isPremium: false).BuildForReconfigure(profileInfo, vpnProfile.Token,
            serverLocation: null, accessCode: null, TestCt);

        Assert.IsNull(free.ClientOptions.DnsServers);
        Assert.AreEqual(string.Join(",", IpNetwork.All.ToIpRanges()),
            string.Join(",", free.ClientOptions.IncludeIpRangesByDevice));

        Assert.IsFalse(free.ClientOptions.AllowAlwaysOn);

        // an engine with no always on: none, whatever the plan
        var engineInfo = new VpnEngineInfo {
            Name = "Test",
            Version = "1.0.0",
            MinContractVersion = VpnServiceContract.MinVersion,
            MaxContractVersion = VpnServiceContract.Version,
            Features = new VpnEngineFeatures()
        };

        var withoutAlwaysOn = await CreateBuilder(app, isPremium: true, engineInfo).BuildForReconfigure(profileInfo,
            vpnProfile.Token, serverLocation: null, accessCode: null, TestCt);

        Assert.IsFalse(withoutAlwaysOn.ClientOptions.AllowAlwaysOn);
    }

    private static VpnServiceOptionsBuilder CreateBuilder(VpnHoodApp app, bool isPremium,
        VpnEngineInfo? vpnEngineInfo = null)
    {
        return new VpnServiceOptionsBuilder(
            settingsService: app.SettingsService,
            premiumFeatureChecker: new PremiumFeatureChecker(isPremium),
            config: app.Config,
            descriptor: app.Descriptor,
            vpnEngineInfo: vpnEngineInfo ?? VpnEngineInfo.VpnHoodEngine,
            resources: app.Resources,
            userAgent: ServerUserAgent,
            proxyEndPointService: app.AppServices.ProxyEndPointService,
            starlinkService: app.AppServices.StarlinkService,
            trackerService: app.AppServices.TrackerService,
            adService: app.AdManager.AdService,
            killSwitchService: null);
    }

    private sealed class PremiumFeatureChecker(bool isAllowed) : IPremiumFeatureChecker
    {
        public bool IsPremiumFeatureAllowed(AppFeature feature) => isAllowed;
    }
}
