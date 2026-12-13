using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Exceptions;
using VpnHood.Core.Client.VpnServices.Host.Sessions;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Test.Tests;

[TestClass]
public class ConnectionInfoBuilderTest : TestBase
{
    // The service's word was timed by the cached clock, up to a second behind: a revoke made just after a person's
    // connect read as older than the connect, which always on then dropped, at a failed connect's end and at a start
    [TestMethod]
    [DoNotParallelize] // it widens the process's cached clock
    public void A_revoke_just_after_a_connect_reads_as_newer_than_the_connect()
    {
        var precision = FastDateTime.Precision;
        try {
            // the cached clock read within its interval, then a person's connect, timed as always on times it
            FastDateTime.Precision = TimeSpan.FromSeconds(10);
            var cachedTime = FastDateTime.UtcNow;
            SpinWait.SpinUntil(() => DateTime.UtcNow > cachedTime);
            var connectTime = DateTime.UtcNow;

            var word = ConnectionInfoBuilder.BuildWithoutClient(ClientState.Disposed, sessionName: null,
                new VpnServiceRevokedException());

            var createdTime = word.CreatedTime ?? throw new AssertFailedException("The word has no time.");
            Assert.IsGreaterThanOrEqualTo(connectTime, createdTime,
                "The revoke made after the connect read as older than it.");
        }
        finally {
            FastDateTime.Precision = precision;
        }
    }
}
