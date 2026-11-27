using Microsoft.Extensions.Logging;
using VpnHood.Net.Packets;
using VpnHood.Net.Packets.Extensions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Jobs;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Core.Tunneling.Channels;

namespace VpnHood.Core.Tunneling;

internal class ChannelManager : IDisposable
{
    private readonly Lock _channelListLock = new();
    private readonly HashSet<IChannel> _disposingChannels = [];
    private readonly HashSet<IStreamForwardingChannel> _streamForwardingChannels = [];
    private readonly List<IStreamPacketChannel> _packetChannels = [];
    private readonly EventHandler<IpPacket> _channelPacketReceived;
    private readonly TimeSpan? _streamForwardingIdleTimeout;
    private bool _disposed;
    private readonly Job _cleanupJob;

    // a copy taken under the lock, as adds and cleanups change the list under its readers
    public IReadOnlyList<IStreamPacketChannel> GetPacketChannels()
    {
        lock (_channelListLock)
            return _packetChannels.ToArray();
    }

    // streamForwardingIdleTimeout: null for no limit
    public ChannelManager(int maxPacketChannelCount, TimeSpan? streamForwardingIdleTimeout,
        EventHandler<IpPacket> channelPacketReceived)
    {
        MaxPacketChannelCount = maxPacketChannelCount;
        _streamForwardingIdleTimeout = streamForwardingIdleTimeout;
        _channelPacketReceived = channelPacketReceived;
        _cleanupJob = new Job(Cleanup, nameof(ChannelManager));
    }

    public int MaxPacketChannelCount {
        get;
        set {
            if (value < 1)
                throw new ArgumentException("Value must equals or greater than 1", nameof(MaxPacketChannelCount));
            field = value;
        }
    }

    // the ones under way: an ended one stays listed until the cleanup, and a session's limit, which counts these,
    // refused a session of many short connections for it
    public int StreamForwardingChannelCount {
        get {
            lock (_channelListLock)
                return _streamForwardingChannels.Count(x => x.State == PacketChannelState.Connected);
        }
    }

    public int PacketChannelCount {
        get {
            lock (_channelListLock)
                return _packetChannels.Count;
        }
    }

    private void RemoveExcessPacketChannels()
    {
        lock (_channelListLock) {
            while (_packetChannels.Count > MaxPacketChannelCount) {
                RemoveChannel(_packetChannels[0]);
            }
        }
    }

    private bool IsChannelExists(IChannel channel)
    {
        lock (_channelListLock) {
            return channel switch {
                IStreamPacketChannel packetChannel => _packetChannels.Contains(packetChannel),
                IStreamForwardingChannel streamForwardingChannel => _streamForwardingChannels.Contains(streamForwardingChannel),
                _ => throw new ArgumentOutOfRangeException(nameof(channel))
            };
        }
    }

    // An IStreamPacketChannel, not any IPacketChannel: a connection, which the manager closes and cleans up. A
    // tunnel's UDP channel lasts as long as its session and stays beside the manager, so it is refused here
    public void AddChannel(IChannel channel)
    {
        lock (_channelListLock) {
            switch (channel) {
                case IStreamPacketChannel packetChannel:
                    AddPacketChannel(packetChannel);
                    break;

                case IStreamForwardingChannel streamForwardingChannel:
                    AddStreamForwardingChannel(streamForwardingChannel);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(channel));
            }
        }
    }

    private void AddPacketChannel(IStreamPacketChannel channel)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(Tunnel));

        if (IsChannelExists(channel))
            throw new Exception("the channel already exists in the collection.");

        // start before adding so if exception occurs, it won't be added to the collection
        //should not be called in lock; its behaviour is unexpected. The receiver goes on first, as a channel may hand
        // on its first packet as it starts, and comes off where the start fails: a channel has one receiver, which a
        // tunnel that refused it would otherwise keep
        channel.PacketReceived += _channelPacketReceived;
        try {
            channel.Start();
        }
        catch {
            channel.PacketReceived -= _channelPacketReceived;
            throw;
        }

        // add to channel list
        lock (_channelListLock) {
            _packetChannels.Add(channel);

            VhLogger.Instance.LogDebug(GeneralEventId.PacketChannel,
                "A channel has been added. Channel: {Channel}, ChannelId: {ChannelId}, " +
                "ChannelCount: {ChannelCount}, State: {State}",
                VhLogger.FormatType(channel), channel.ChannelId, _packetChannels.Count, channel.State);
        }

        // The closing and dead channels leave first, so only live ones count against the maximum: a client replacing a
        // closing channel would otherwise cost a full tunnel its oldest healthy one. One that starts closing or dies
        // after the cleanup still counts, as neither takes a lock, and the trim may dispose the oldest instead, healthy
        // or not, with its queued packets. Left so: the gap is microseconds, and a lock would tie every channel, its
        // Dispose included, to a manager it is built before
        CleanupChannels();
        RemoveExcessPacketChannels();
    }

    private void AddStreamForwardingChannel(IStreamForwardingChannel channel)
    {
        if (_disposed)
            throw new ObjectDisposedException(nameof(Tunnel));

        if (IsChannelExists(channel))
            throw new Exception("the channel already exists in the collection.");

        channel.Start();

        // should not be called in lock; its behaviour is unexpected
        lock (_channelListLock) {
            _streamForwardingChannels.Add(channel);

            VhLogger.Instance.LogDebug(GeneralEventId.StreamForwardingChannel,
                "A channel has been added. Channel: {Channel}, ChannelId: {ChannelId}, " +
                "ChannelCount: {ChannelCount}, State: {State}",
                VhLogger.FormatType(channel), channel.ChannelId, _streamForwardingChannels.Count, channel.State);
        }
    }

    public void RemoveChannel(IChannel channel, bool dispose = true)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        RemoveChannelInternal(channel, dispose);
    }

    // also the manager's own disposal, which removes every channel once it reads as disposed
    private void RemoveChannelInternal(IChannel channel, bool dispose)
    {
        switch (channel) {
            case IStreamPacketChannel packetChannel:
                packetChannel.PacketReceived -= _channelPacketReceived;
                RemoveChannel(_packetChannels, packetChannel, GeneralEventId.PacketChannel, dispose);
                break;

            case IStreamForwardingChannel streamForwardingChannel:
                RemoveChannel(_streamForwardingChannels, streamForwardingChannel, GeneralEventId.StreamForwardingChannel, dispose);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(channel));
        }
    }

    private void RemoveChannel<T>(ICollection<T> channels, T channel, EventId eventId, bool dispose) 
        where T : IChannel
    {
        lock (_channelListLock) {
            // remove from both channel and _disposingChannels
            _disposingChannels.Remove(channel);
            channels.Remove(channel);

            // log the removal of the channel
            VhLogger.Instance.LogDebug(eventId,
                "A channel has been removed. Channel: {Channel}, ChannelId: {ChannelId}, " +
                "ChannelCount: {ChannelCount}, State: {State}",
                VhLogger.FormatType(channel), channel.ChannelId, channels.Count, channel.State);
        }

        // its graceful close, not waited for: a reusable connection goes back to its pool
        if (dispose)
            _ = channel.TryDisposeAsync();
    }

    private ValueTask Cleanup(CancellationToken cancellationToken)
    {
        RemoveIdleStreamForwardingChannels();
        CleanupChannels();
        return default;
    }

    // A forwarded connection that passed nothing either way for the limit: its destination never answered, or its client
    // went without a close, as a phone that changes networks does, whose half-open connection nothing else ends while
    // the session lives. Left so, as each is rare after an hour: the close cuts the read its tunnel connection waits on,
    // so that connection is not reused, and a chunk the speed limit holds counts as idle
    private void RemoveIdleStreamForwardingChannels()
    {
        // zero or less is no limit, Timeout.InfiniteTimeSpan among them, where it would close every quiet one
        if (_streamForwardingIdleTimeout is not { } idleTimeout || idleTimeout <= TimeSpan.Zero || _disposed)
            return;

        // the time passed, not a cutoff, which a limit as large as TimeSpan.MaxValue would make throw
        var now = FastDateTime.UtcNow;
        IStreamForwardingChannel[] idleChannels;
        lock (_channelListLock)
            idleChannels = _streamForwardingChannels.Where(x => now - x.LastActivityTime > idleTimeout).ToArray();

        foreach (var channel in idleChannels) {
            VhLogger.Instance.LogDebug(GeneralEventId.StreamForwardingChannel,
                "Closing an idle StreamForwardingChannel. ChannelId: {ChannelId}, LastActivityTime: {LastActivityTime}",
                channel.ChannelId, channel.LastActivityTime);

            // the manager's own disposal may have taken it meanwhile: a second removal does nothing
            RemoveChannelInternal(channel, dispose: true);
        }
    }

    public void CleanupChannels()
    {
        CleanupChannels(_streamForwardingChannels);
        CleanupChannels(_packetChannels);

        // remove the disposed channels
        lock (_channelListLock) {
            var disposedChannels = _disposingChannels.Where(x => x.State == PacketChannelState.Disposed);
            foreach (var channel in disposedChannels.ToArray()) {
                RemoveChannel(channel);
            }

            RemoveExcessClosingPacketChannels();
        }
    }

    // A peer can close channels faster than their grace ends them, each one holding its connection meanwhile, so at most
    // twice the maximum stay closing: the ones that began closing first go at once. With the live ones that began
    // closing since the last cleanup, a session holds at most three times the maximum, each for 15 to 55 s: its grace,
    // then its lifetime job's next run
    private void RemoveExcessClosingPacketChannels()
    {
        var maxClosingCount = 2 * MaxPacketChannelCount;
        if (_disposingChannels.Count <= maxClosingCount)
            return;

        var closingChannels = _disposingChannels.OfType<IStreamPacketChannel>().ToArray();
        var excessChannels = closingChannels
            .OrderBy(x => x.CloseTime)
            .Take(closingChannels.Length - maxClosingCount);

        foreach (var channel in excessChannels)
            RemoveChannelInternal(channel, dispose: true);
    }

    private void CleanupChannels<T>(ICollection<T> channels) where T : IChannel
    {
        lock (_channelListLock) {
            // prepare the unstable channels for disposal
            var deadChannels = channels.Where(x => x.State != PacketChannelState.Connected);

            // ToArray is required to prevent change in foreach
            foreach (var channel in deadChannels.ToArray()) {
                _disposingChannels.Add(channel);
                channels.Remove(channel);
            }
        }
    }

    public Task RunJob()
    {
        CleanupChannels();
        return Task.CompletedTask;
    }

    // the packet's channel, picked by its source port so a flow keeps to one channel; the count and the pick share
    // one lock
    public IStreamPacketChannel GetPacketChannel(IpPacket ipPacket)
    {
        lock (_channelListLock) {
            var channelCount = _packetChannels.Count;
            var channelIndex = channelCount switch {
                0 => throw new Exception("No available PacketChannel to send packets."),
                1 => 0,
                _ when ipPacket.IsFragment => 0, // only a datagram's first piece holds its ports
                _ => ipPacket.Protocol switch {
                    IpProtocol.Tcp => ipPacket.ExtractTcp().SourcePort % channelCount,
                    IpProtocol.Udp => ipPacket.ExtractUdp().SourcePort % channelCount,
                    _ => 0
                }
            };

            return _packetChannels[channelIndex];
        }
    }

    public void RemoveChannels<T>(bool dispose = true) where T : IChannel
    {
        // both lists: a stream forwarding channel is never in the packet channels
        IChannel[] channels;
        lock (_channelListLock)
            channels = _packetChannels.Concat<IChannel>(_streamForwardingChannels).Where(x => x is T).ToArray();

        foreach (var channel in channels)
            RemoveChannel(channel, dispose);
    }

    public void Dispose()
    {
        // first, so an add waiting on the lock below, or one a channel's own disposal makes, is refused rather than
        // joining a manager that lets its channels go
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        // remove all channels and dispose them
        lock (_channelListLock) {
            // their quick closes: the tunnel ends with them
            foreach (var channel in _streamForwardingChannels.ToArray()) {
                RemoveChannelInternal(channel, dispose: false);
                channel.Dispose();
            }

            foreach (var channel in _packetChannels.ToArray()) {
                RemoveChannelInternal(channel, dispose: false);
                channel.Dispose();
            }

            // dispose all disposing channels
            foreach (var channel in _disposingChannels) {
                if (channel is IPacketChannel packetChannel)
                    packetChannel.PacketReceived -= _channelPacketReceived;
                channel.Dispose();
            }

            _disposingChannels.Clear();
        }

        _cleanupJob.Dispose();
    }
}