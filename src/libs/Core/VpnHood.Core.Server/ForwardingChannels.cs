using System.Runtime.CompilerServices;
using VpnHood.Core.Tunneling.Channels;
using VpnHood.Net.Toolkit.Net;

namespace VpnHood.Core.Server;

// A session's forwarded TCP channels, each with the destination its client asked for, before the mapper, so a block
// that comes later finds the ones it covers. Held weakly, as the tunnel holds a channel only while it lives: an ended
// one goes with the tunnel's cleanup, and a disposed session keeps none. Its session's admission lock orders its use
internal sealed class ForwardingChannels
{
    private readonly ConditionalWeakTable<IStreamForwardingChannel, StrongBox<IpEndPointValue>> _requestedEndPoints = new();

    public void Add(IStreamForwardingChannel channel, IpEndPointValue requestedEndPoint)
    {
        _requestedEndPoints.Add(channel, new StrongBox<IpEndPointValue>(requestedEndPoint));
    }

    // takes out the channels under way that the policy blocks now, for their close; an ended one is skipped
    public IReadOnlyList<IStreamForwardingChannel> RemoveBlocked(SessionPolicy policy)
    {
        var blockedChannels = _requestedEndPoints
            .Where(x => x.Key.State != PacketChannelState.Disposed && policy.IsBlocked(IpProtocol.Tcp, x.Value.Value))
            .Select(x => x.Key)
            .ToArray();

        foreach (var channel in blockedChannels)
            _requestedEndPoints.Remove(channel);

        return blockedChannels;
    }
}
