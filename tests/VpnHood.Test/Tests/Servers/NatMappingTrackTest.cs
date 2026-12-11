using System.Net;
using VpnHood.Core.Common.Configuration;
using VpnHood.Core.Server;
using VpnHood.Core.Server.NatMappings;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Test.Device;
using VpnHood.Test.Extensions;

namespace VpnHood.Test.Tests.Servers;

[TestClass]
public class NatMappingTrackTest : TestBase
{
    [TestMethod]
    public async Task A_NAT_mapping_lands_in_the_track_log_under_the_session_that_holds_its_source()
    {
        using var accessManager = await TestHelper.CreateAccessManager();
        accessManager.ServerConfig.UpdateStatusInterval = TimeSpan.FromMilliseconds(500);
        accessManager.ServerConfig.TrackingOptions.TrackLocalPort = true;
        using var watcher = new TestNatMappingWatcher(
            [ServerTransportDefaults.VirtualIpNetworkV4, ServerTransportDefaults.VirtualIpNetworkV6]);
        await using var server = await TestHelper.CreateServer(accessManager, natMappingWatcher: watcher);
        Assert.IsTrue(watcher.IsStarted);

        var accessToken = await TestHelper.CreateAccessToken(server);
        await using var client1 = await TestHelper.CreateClient(accessToken);
        await using var client2 = await TestHelper.CreateClient(accessToken);
        var session1 = server.SessionManager.GetSessionById(client1.SessionId);
        var session2 = server.SessionManager.GetSessionById(client2.SessionId);
        Assert.IsNotNull(session1);
        Assert.IsNotNull(session2);

        // an address no session holds names nobody; then the port a connection left by, as an abuse report gives
        // it, under the session whose address it came from, which also shows the first one was handled
        using var capture = TrackLogCapture.Start("SrcPort 4273");
        watcher.Add(CreateMapping(new IpEndPointValue(IPAddress.Parse("10.255.255.254"), 40002), mappedPort: 42737));
        watcher.Add(CreateMapping(new IpEndPointValue(session2.VirtualIps.IpV4, 40001), mappedPort: 42736));

        await VhTestUtil.AssertEqualsWait(1, () => capture.Lines.Count, cancellationToken: TestCt);
        var line = capture.Lines.Single();
        StringAssert.Contains(line, $"SessionId {session2.SessionId}\t");
        StringAssert.Contains(line, "SrcPort 42736");
        StringAssert.Contains(line, "\tNat");
        Assert.DoesNotContain($"SessionId {session1.SessionId}\t", line);

        // the watch costs a look at each connection, so it runs only while the port is logged
        accessManager.ServerConfig.TrackingOptions.TrackLocalPort = false;
        accessManager.ServerConfig.ConfigCode = Guid.NewGuid().ToString();
        await VhTestUtil.AssertEqualsWait(false, () => watcher.IsStarted, cancellationToken: TestCt);
    }

    // the track log names the session that holds a mapping's address when the line is written, a moment after the
    // mapping: right only while a released address does not go to another session at once, even where the allocation
    // comes round to it just as it is released
    [TestMethod]
    public async Task A_released_virtual_IP_rests_before_it_goes_to_another_session()
    {
        Directory.CreateDirectory(TestHelper.WorkingPath);
        await using var server = await TestHelper.CreateServer();
        await using var client = await TestHelper.CreateClient(await TestHelper.CreateAccessToken(server));
        var session = server.GetSession(client);

        // 13 addresses each (.2 to .14): the first is held, the second only allocated, so free, and the rest held
        var virtualIpManager = new VirtualIpManager(IpNetwork.Parse("10.10.0.0/28"), IpNetwork.Parse("fd00::/124"),
            Path.Combine(TestHelper.WorkingPath, "last_virtual_ips.json"));
        var released = await virtualIpManager.Allocate(TestCt);
        virtualIpManager.Add(released, session);
        var free = await virtualIpManager.Allocate(TestCt);
        for (var i = 0; i < 11; i++)
            virtualIpManager.Add(await virtualIpManager.Allocate(TestCt), session);

        // the allocation comes round to the first address just as its session releases it: the free one goes
        virtualIpManager.Release(released, session);
        var next = await virtualIpManager.Allocate(TestCt);
        Assert.AreEqual(free.IpV4, next.IpV4);
        Assert.AreEqual(free.IpV6, next.IpV6);

        // one more before that session holds it: the resting one goes, with a warning, as the network has no other,
        // not the one just allocated
        var last = await virtualIpManager.Allocate(TestCt);
        Assert.AreEqual(released.IpV4, last.IpV4);
        Assert.AreEqual(released.IpV6, last.IpV6);
    }

    private static NatMapping CreateMapping(IpEndPointValue source, int mappedPort)
    {
        return new NatMapping(IpProtocol.Tcp,
            SourceEndPoint: source,
            MappedEndPoint: new IpEndPointValue(IPAddress.Parse("203.0.113.7"), mappedPort),
            DestinationEndPoint: new IpEndPointValue(IPAddress.Parse("198.51.100.9"), 443),
            CreatedTime: DateTime.UtcNow);
    }
}
