using VpnHood.Core.Common.Messaging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Core.Tunneling;

/// <summary>
/// Tracks tunnel traffic as two independent directions, and holds the session's speed limit: one bucket per
/// direction, which every path of the session charges, so the limit covers all of its traffic. A sender
/// waits on it once per turn (the tunnel's queue for its packets, each forwarding stream for its reads), so its
/// senders share it equally; a receiver only enforces it, slowing a stream or dropping a datagram the peer
/// sent past the limit.
/// For session-facing limits, server download maps to send and server upload maps to receive.
/// </summary>
public class TrafficMeter : IDisposable
{
    private readonly TrafficMeterItem _sent;
    private readonly TrafficMeterItem _received;
    private bool _disposed;

    /// <summary>Initializes a new instance of the <see cref="TrafficMeter"/> class, with no limit.</summary>
    public TrafficMeter()
    {
        _sent = new TrafficMeterItem();
        _received = new TrafficMeterItem();
    }

    /// <summary>
    /// Gets the total traffic transferred.
    /// </summary>
    public Traffic Traffic => new(_sent.Traffic, _received.Traffic);

    /// <summary>
    /// Gets or sets the bytes the network carries for each byte of <see cref="Traffic"/>. The default is 1.
    /// </summary>
    public double OverheadFactor { get; init; } = 1;

    /// <summary>
    /// Gets the traffic as the network carries it: <see cref="Traffic"/> times the <see cref="OverheadFactor"/>.
    /// </summary>
    public Traffic NetworkTraffic {
        get {
            var traffic = Traffic;
            return new Traffic(
                sent: (long)(traffic.Sent * OverheadFactor),
                received: (long)(traffic.Received * OverheadFactor));
        }
    }

    /// <summary>
    /// Gets the last activity time.
    /// </summary>
    public DateTime LastActivityTime { get; private set; } = FastDateTime.UtcNow;

    /// <summary>
    /// The maximum allowed speed (bytes per second) for throttling; 0 means unlimited.
    /// </summary>
    public Traffic MaxSpeed {
        get => new(_sent.MaxSpeed, _received.MaxSpeed);
        init {
            _sent.MaxSpeed = value.Sent;
            _received.MaxSpeed = value.Received;
        }
    }

    /// <summary>
    /// What may pass at full speed after a pause (bytes), before the limit holds.
    /// </summary>
    public Traffic MaxSpeedBurst {
        get => new(_sent.Burst, _received.Burst);
        init {
            _sent.Burst = value.Sent;
            _received.Burst = value.Received;
        }
    }

    /// <summary>
    /// Gets the current transfer speed.
    /// </summary>
    public Traffic Speed => new(_sent.Speed, _received.Speed);

    /// <summary>
    /// A turn at each limit (bytes): what a sender or a receiver charges between two waits.
    /// </summary>
    internal Traffic TurnLength => new(_sent.TurnLength, _received.TurnLength);

    /// <summary>
    /// Reports sent bytes to the traffic meter. This method is thread-safe.
    /// </summary>
    /// <param name="bytes">The bytes.</param>
    /// <exception cref="ObjectDisposedException">The meter is disposed.</exception>
    public void OnSent(long bytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _sent.OnTraffic(bytes);
        LastActivityTime = FastDateTime.UtcNow;
    }

    /// <summary>
    /// Reports received bytes to the traffic meter. This method is thread-safe.
    /// </summary>
    /// <param name="bytes">The bytes.</param>
    /// <exception cref="ObjectDisposedException">The meter is disposed.</exception>
    public void OnReceived(long bytes)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _received.OnTraffic(bytes);
        LastActivityTime = FastDateTime.UtcNow;
    }

    /// <summary>
    /// Charges bytes to the send limit, and waits while the session is past it.
    /// </summary>
    /// <param name="bytes">The bytes.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes after the delay this charge calls for.</returns>
    /// <remarks>
    /// It completes at once where the debt is below 20 milliseconds, otherwise after the debt's time, at most a day;
    /// other charges meanwhile may leave the session past its limit.
    /// </remarks>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public ValueTask ThrottleSendAsync(long bytes, CancellationToken cancellationToken)
    {
        return _sent.ThrottleAsync(bytes, cancellationToken);
    }

    /// <summary>
    /// Charges bytes to the send limit without waiting, for a sender that waits once per turn.
    /// </summary>
    internal void ChargeSend(long bytes)
    {
        _sent.Charge(bytes);
    }

    /// <summary>
    /// Charges bytes to the receive limit, and waits while the session is past it.
    /// </summary>
    /// <param name="bytes">The bytes.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes after the delay this charge calls for.</returns>
    /// <remarks>
    /// It completes at once where the debt is below 20 milliseconds, otherwise after the debt's time, at most a day;
    /// other charges meanwhile may leave the session past its limit.
    /// </remarks>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public ValueTask ThrottleReceiveAsync(long bytes, CancellationToken cancellationToken)
    {
        return _received.ThrottleAsync(bytes, cancellationToken);
    }

    /// <summary>
    /// For a receiver that cannot wait: charges bytes to the receive limit, or returns true, charging nothing,
    /// when they are past it and should be dropped.
    /// </summary>
    /// <param name="bytes">The bytes.</param>
    /// <returns>
    /// <see langword="true"/> where the bytes are past the limit and should be dropped; otherwise,
    /// <see langword="false"/>, and they are charged.
    /// </returns>
    public bool ShouldThrottleReceive(long bytes)
    {
        return _received.ShouldThrottle(bytes);
    }

    /// <summary>Releases the meter, which then takes no more traffic.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        _sent.Dispose();
        _received.Dispose();
    }
}
