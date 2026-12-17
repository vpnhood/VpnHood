using VpnHood.Net.Toolkit.Net;

namespace VpnHood.Core.Server.NetProtection;

// What a NetProtector tells the session it protects
internal interface INetProtectorCallbacks
{
    // BitTorrent was blocked: the first since the last report alone, as a torrent app tries its peers again and again
    void OnBitTorrentBlocked(IpProtocol protocol, IpEndPointValue destinationEndPoint);
}
