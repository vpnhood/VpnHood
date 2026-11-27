using VpnHood.AppLogic.Api.Exceptions;
using VpnHood.AppLogic.Test.Dom;
using VpnHood.Core.Client.Abstractions.Exceptions;

namespace VpnHood.AppLogic.Test.Tests;

[TestClass]
public class DiagnoserTest : TestAppBase
{
    [TestMethod]
    public async Task NormalConnect_NoInternet()
    {
        // create server
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);
        token.ServerToken.HostEndPoints = [MockEps.HttpV4EndPointInvalid];

        // create client
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AutoDiagnose = true;
        appOptions.ConnectTimeout = TimeSpan.FromSeconds(30);
        await using var clientApp = TestAppHelper.CreateClientApp(appOptions: appOptions);
        var vpnProfile = clientApp.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        // ************
        // NoInternetException
        clientApp.Diagnoser.TestHttpUris = [MockEps.HttpUrlInvalid];
        clientApp.Diagnoser.TestNsIpEndPoints = [MockEps.HttpV4EndPointInvalid];
        clientApp.Diagnoser.TestPingIpAddresses = [MockEps.IpInvalid];
        await Assert.ThrowsExactlyAsync<NoInternetException>(() =>
            clientApp.Connect(vpnProfile.VpnProfileId, TestCt));

        Assert.AreEqual(nameof(NoInternetException), clientApp.State.LastError?.TypeName);
    }

    [TestMethod]
    public async Task UnreachableServer()
    {
        await using var dom = await AppClientServerDom.CreateWithNullCapture(TestAppHelper);

        // change access key endpoint
        var token = dom.VpnProfile.Token;
        token.ServerToken.HostEndPoints = [MockEps.HttpV4EndPointInvalid];
        var vpnProfile = dom.App.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        // ************
        // NoInternetException
        await Assert.ThrowsExactlyAsync<UnreachableServerException>(() =>
            dom.App.Connect(vpnProfile.VpnProfileId, TestCt, diagnose: true));

        Assert.AreEqual(nameof(UnreachableServerException), dom.App.State.LastError?.TypeName);
    }

    // a canceled check's probes all failed for the cancel, which read as no internet
    [TestMethod]
    public async Task A_canceled_network_check_comes_back_canceled()
    {
        await using var clientApp = TestAppHelper.CreateClientApp();
        using var cancellationTokenSource = new CancellationTokenSource();
        await cancellationTokenSource.CancelAsync();

        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            clientApp.Diagnoser.CheckPureNetwork(cancellationTokenSource.Token));
    }

    // the check after the failure ran on the canceled token, so a canceled connect came back as no internet
    [TestMethod]
    public async Task A_canceled_connect_comes_back_canceled_not_as_no_internet()
    {
        await using var server = await TestHelper.CreateServer();
        var token = await TestHelper.CreateAccessToken(server);

        // the service takes its time to start, so the cancel comes while the connect waits for it, whatever the network
        using var device = TestHelper.CreateNullDevice();
        device.StartServiceDelay = TimeSpan.FromSeconds(100);

        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AutoDiagnose = true;
        appOptions.ConnectTimeout = TimeSpan.FromSeconds(30);
        await using var clientApp = TestAppHelper.CreateClientApp(appOptions, device);
        var vpnProfile = clientApp.VpnProfileService.ImportAccessKey(token.ToAccessKey());

        // where the check did run, these say no internet at once
        clientApp.Diagnoser.TestHttpUris = [MockEps.HttpUrlInvalid];
        clientApp.Diagnoser.TestNsIpEndPoints = [MockEps.HttpV4EndPointInvalid];
        clientApp.Diagnoser.TestPingIpAddresses = [MockEps.IpInvalid];

        using var cancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        cancellationTokenSource.CancelAfter(TimeSpan.FromMilliseconds(500));
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            clientApp.Connect(vpnProfile.VpnProfileId, cancellationTokenSource.Token));

        Assert.AreNotEqual(nameof(NoInternetException), clientApp.State.LastError?.TypeName);
    }
}