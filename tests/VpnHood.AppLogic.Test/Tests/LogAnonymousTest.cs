using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Utils;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Test.Device;

namespace VpnHood.AppLogic.Test.Tests;

// The log redacts identifying values unless its options turn that off, as they start in a Debug build, or the
// /log:show-ips debug command shows them, whatever the options say. Read from the options a connect hands the VPN
// service, which starts its log with them; the app's own log takes the same at its start and at each connect.
[TestClass]
public class LogAnonymousTest : TestAppBase
{
    [TestMethod]
    public void The_options_redact_the_values_except_in_a_Debug_build()
    {
        Assert.IsTrue(CreateHeadOptions(isDebugMode: false).LogServiceOptions.LogAnonymous, "a release build");
        Assert.IsFalse(CreateHeadOptions(isDebugMode: true).LogServiceOptions.LogAnonymous, "a Debug build");
        Assert.IsTrue(new LogServiceOptions().LogAnonymous, "options a head sets in their place");
    }

    [TestMethod]
    public async Task A_Debug_build_redacts_the_values_where_its_options_turn_that_on()
    {
        var appOptions = TestAppHelper.CreateAppOptions(isDebugMode: true);
        appOptions.LogServiceOptions.LogAnonymous = true;

        Assert.IsTrue(await ConnectAndReadLogAnonymous(appOptions));
    }

    [TestMethod]
    public async Task A_release_build_shows_the_values_where_its_options_turn_that_off()
    {
        var appOptions = TestAppHelper.CreateAppOptions(isDebugMode: false);
        appOptions.LogServiceOptions.LogAnonymous = false;

        Assert.IsFalse(await ConnectAndReadLogAnonymous(appOptions));
    }

    [TestMethod]
    public async Task The_debug_command_shows_the_values_whatever_the_options_say()
    {
        var appOptions = TestAppHelper.CreateAppOptions(isDebugMode: false);
        appOptions.LogServiceOptions.LogAnonymous = true;

        Assert.IsFalse(await ConnectAndReadLogAnonymous(appOptions, debugData1: DebugCommands.LogShowIps));
    }

    // the options as a head makes them, with only what it must set
    [TestMethod]
    public async Task A_release_build_redacts_the_values_without_the_debug_command()
    {
        // its options' default, which the first test pins; the helper's own turn it off for every test's log
        var appOptions = TestAppHelper.CreateAppOptions(isDebugMode: false);
        appOptions.LogServiceOptions.LogAnonymous = true;

        Assert.IsTrue(await ConnectAndReadLogAnonymous(appOptions));
    }

    private AppOptions CreateHeadOptions(bool isDebugMode)
    {
        return new AppOptions(TestAppHelper.CreateAppOptionsContext(), isDebugMode) {
            AppIdBase = "com.vpnhood.client",
            PackageTitle = "VpnHoodTest",
            CompanyName = "VpnHood",
            LogoAssetPath = "images/logo-client.png",
            PrivacyConsentAssetName = "privacy-consent-client"
        };
    }

    // the redaction the VPN service's log takes from a connect
    private async Task<bool> ConnectAndReadLogAnonymous(AppOptions appOptions, string? debugData1 = null)
    {
        await using var server = await TestHelper.CreateServer();
        var device = new TestDevice(TestAppHelper, _ => new TestNullVpnAdapter());
        await using var app = TestAppHelper.CreateClientApp(appOptions, device);
        app.UserSettings.DebugData1 = debugData1;

        var vpnProfile = app.VpnProfileService.ImportAccessKey((await TestHelper.CreateAccessToken(server)).ToAccessKey());
        await app.Connect(vpnProfile.VpnProfileId, cancellationToken: TestCt);
        await app.WaitForState(AppConnectionState.Connected, TestCt);

        var options = await new VpnServiceOptionsFile(device.VpnServiceConfigFolder).Read(TestCt);
        return options.ClientOptions.LogServiceOptions.LogAnonymous;
    }
}
