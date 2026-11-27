using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Tunneling.Channels;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Test.Providers;

// a forwarded connection whose last activity the test sets, and which ends when disposed
public class TestStreamForwardingChannel : IStreamForwardingChannel
{
    public string ChannelId { get; } = Guid.NewGuid().ToString();
    public DateTime LastActivityTime { get; set; } = FastDateTime.UtcNow;
    public Traffic Traffic { get; } = new();
    public PacketChannelState State { get; private set; } = PacketChannelState.NotStarted;

    public void Start() => State = PacketChannelState.Connected;

    public void Dispose() => State = PacketChannelState.Disposed;

    public ValueTask DisposeAsync()
    {
        Dispose();
        return default;
    }
}
