using VpnHood.Core.Server.NetProtection;
using VpnHood.Net.Toolkit.Net;

namespace VpnHood.Test.Providers;

// Counts what a NetProtector tells its session
internal class TestNetProtectorCallbacks : INetProtectorCallbacks
{
    public int BitTorrentCount { get; private set; }

    public void OnBitTorrentBlocked(IpProtocol protocol, IpEndPointValue destinationEndPoint)
    {
        BitTorrentCount++;
    }
}
