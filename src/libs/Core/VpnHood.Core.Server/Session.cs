using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Filtering.Abstractions;
using VpnHood.Net.Packets;
using VpnHood.Net.Packets.Extensions;
using VpnHood.Core.Server.NatMappings;
using VpnHood.Core.Server.Access.Managers;
using VpnHood.Core.Server.Access.Messaging;
using VpnHood.Core.Server.Exceptions;
using VpnHood.Core.Server.NetProtection;
using VpnHood.Core.Server.Utils;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Sockets;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Core.Tunneling;
using VpnHood.Core.Tunneling.Channels;
using VpnHood.Core.Tunneling.Connections;
using VpnHood.Core.Tunneling.Exceptions;
using VpnHood.Core.Tunneling.Messaging;
using VpnHood.Core.Tunneling.Forwarding;
using VpnHood.Core.Tunneling.Utils;
using VpnHood.Net.VpnAdapters.Abstractions;
using VpnHood.Core.Common.Configuration;

namespace VpnHood.Core.Server;

internal class Session : IDisposable
{
    private const double ReceiveSpeedGrace = 1.2;

    // What the network adds to a session's traffic: the encryption, the packet headers and the acknowledgements, which a
    // hosting company and a mobile carrier count too. Our servers' real rates were 1.05 to 1.13 (2026-12)
    private const double TrafficOverheadFactor = 1.12;

    private readonly IAccessManager _accessManager;
    private readonly IVpnAdapter? _vpnAdapter;
    private readonly ISocketFactory _socketFactory;
    private readonly ForwardingManager _forwardingManager;
    private readonly Lock _verifyRequestLock = new(); // TCP forwarding's admission, and a new policy's swap
    private readonly Lock _udpSwitchLock = new(); // the newest datagram turns UDP on, a TCP request off, one at a time
    private readonly TransferBufferSize _streamForwardingBufferSize;
    private readonly TransferBufferSize? _tcpKernelBufferSize;

    // the forwarded TCP channels by the destination each asked for, so a later block closes them; under the
    // admission lock
    private readonly ForwardingChannels _forwardingChannels = new();

    // the client's virtual IPs as values, for the source check of each packet; set before the session is shared
    private readonly IpAddressValue _virtualIpV4;
    private readonly IpAddressValue _virtualIpV6;

    private readonly EventReporter _maxTcpChannelExceptionReporter = new(
        "Maximum TcpChannel has been reached.", GeneralEventId.NetProtect);

    private readonly EventReporter _maxTcpConnectWaitExceptionReporter = new(
        "Maximum TcpConnectWait has been reached.", GeneralEventId.NetProtect);

    private readonly EventReporter _filterBlockDestinationReporter = new("Some destinations have been blocked.", GeneralEventId.NetProtect);
    private readonly EventReporter _filterBadSourceReporter = new("Some packets with invalid sources have been blocked.", GeneralEventId.NetProtect);

    private readonly NetProtector _netProtector;

    // its configuration's policy, which a later configuration replaces; a packet's checks read it once
    private SessionPolicy _policy;

    private Traffic _prevTraffic = new();
    private long _responseRequestTimestamp; // when the request whose reply is Response went out
    private int _tcpConnectWaitCount;
    private bool _disposing;
    private readonly Lock _stateLock = new();

    public Tunnel Tunnel { get; }

    // its UDP, which its tunnel owns; none below the UDP protocol, as such a client was offered no UDP port
    internal ServerUdpPacketChannel? UdpChannel { get; }

    // the session's limit and traffic count, which its tunnel, channels and streams share
    public TrafficMeter TrafficMeter { get; }
    public ulong SessionId { get; }
    public byte[] SessionKey { get; }
    public SessionResponse Response { get; private set; }
    public bool IsDisposed => DisposedTime != null;
    public DateTime? DisposedTime { get; private set; }
    public SessionExtraData ExtraData { get; }
    public int ProtocolVersion { get; }
    public int TcpConnectWaitCount => _tcpConnectWaitCount;
    public int NetScanErrorCount => _netProtector.NetScanErrorCount;
    public int TcpChannelCount => Tunnel.StreamForwardingChannelCount + Tunnel.PacketChannelCount;


    public int UdpConnectionCount => _forwardingManager.UdpClientCount;
    public DateTime LastActivityTime => TrafficMeter.LastActivityTime;
    public DateTime LastReportTime { get; private set; } = FastDateTime.UtcNow; // its bytes last taken for a report
    public VirtualIpBundle VirtualIps { get; }
    public bool StartPadding { get; } // as its hello told the client

    // The TCP transport its hello agreed, as packets or by forwarding, kept until the client connects again, across a
    // recovery too: the client sends TCP as its hello told it, so a configuration that took one away from a live
    // session would leave its TCP no way
    internal bool AllowTcpPacket { get; }
    internal bool AllowTcpForwarding { get; }
    internal SessionPolicy Policy => Volatile.Read(ref _policy);

    // allowTcpPacket, allowTcpForwarding, startPadding: the terms its hello agreed, which a recovery gives from its
    // record; null for the policy's
    internal Session(IAccessManager accessManager,
        IVpnAdapter? vpnAdapter,
        ISocketFactory socketFactory,
        SessionResponseEx sessionResponseEx,
        SessionPolicy policy,
        SessionExtraData extraData,
        VirtualIpBundle virtualIps,
        bool? allowTcpPacket,
        bool? allowTcpForwarding,
        bool? startPadding)
    {
        var sessionTuple = Tuple.Create("SessionId", (object?)sessionResponseEx.SessionId);
        var logScope = new LogScope();
        logScope.Data.Add(sessionTuple);

        // the rest of its options it takes at its making only: its forwarders, buffers and tunnel take them at their
        // start, and the hello tells the client of them
        var options = policy.SessionOptions;
        _accessManager = accessManager;
        _vpnAdapter = vpnAdapter;
        _socketFactory = socketFactory;
        _forwardingManager = new ForwardingManager(socketFactory, new ForwardingManagerOptions {
            UdpTimeout = options.UdpTimeoutValue,
            IcmpTimeout = options.IcmpTimeoutValue,
            MaxUdpClientCount = options.MaxUdpClientCountValue,
            MaxPingClientCount = options.MaxIcmpClientCountValue,
            UdpBufferSize = options.UdpForwardingBufferSizeValue ?? ServerTransportDefaults.UdpForwardingBufferSize,
            LogScope = logScope,
            IsPingSupported = true,
            PacketForwarderCallbacks = new PacketForwarderCallbacks(this),
            PacketQueueCapacity = TransportDefaults.PacketForwardingQueueCapacity
        });
        _forwardingManager.PacketReceived += Forwarder_PacketsReceived;
        _streamForwardingBufferSize = options.StreamForwardingBufferSize ?? ServerTransportDefaults.StreamForwardingBufferSize;
        _tcpKernelBufferSize = options.TcpKernelBufferSize;
        _policy = policy;
        _maxTcpConnectWaitExceptionReporter.LogScope.Data.AddRange(logScope.Data);
        _maxTcpChannelExceptionReporter.LogScope.Data.AddRange(logScope.Data);
        _filterBlockDestinationReporter.LogScope.Data.AddRange(logScope.Data);
        _netProtector = new NetProtector(policy.NetProtectorOptions, logScope, new NetProtectorCallbacks(this));
        StartPadding = startPadding ?? options.StartPaddingValue;
        AllowTcpPacket = allowTcpPacket ?? policy.AllowTcpPacket;
        AllowTcpForwarding = allowTcpForwarding ?? policy.AllowTcpForwarding;
        ExtraData = extraData;
        VirtualIps = virtualIps;
        _virtualIpV4 = virtualIps.IpV4.ToValue();
        _virtualIpV6 = virtualIps.IpV6.ToValue();
        Response = sessionResponseEx;
        Response.AccessUsage?.TrafficOverheadFactor = TrafficOverheadFactor;
        ProtocolVersion = sessionResponseEx.ProtocolVersion;
        SessionId = sessionResponseEx.SessionId;
        SessionKey = sessionResponseEx.SessionKey ?? throw new InvalidOperationException(
            $"{nameof(sessionResponseEx)} does not have {nameof(sessionResponseEx.SessionKey)}!");

        // the server shapes what it sends, the client's download; what it receives it only enforces, a little
        // looser than the client shapes it, so an honest client is never held
        var maxSpeedMbps = sessionResponseEx.AccessInfo?.MaxSpeedMbps ?? new Traffic();
        TrafficMeter = new TrafficMeter {
            MaxSpeed = new Traffic(
                sent: maxSpeedMbps.Received * 1_000_000 / 8,
                received: (long)(maxSpeedMbps.Sent * 1_000_000d / 8 * ReceiveSpeedGrace)),
            MaxSpeedBurst = new Traffic(
                sent: TransportDefaults.MaxSpeedBurst,
                received: (long)(TransportDefaults.MaxSpeedBurst * ReceiveSpeedGrace)),
            OverheadFactor = TrafficOverheadFactor
        };

        // Compatibility (2026-10): a session below protocol 14 gets the legacy UDP, and one below the legacy UDP's
        // protocol none; drop once MinClientProtocolVersion is 14 and the sessions from before it have ended, as a
        // recovered session keeps its protocol
        UdpChannel = ProtocolVersion >= UdpDatagram.MinLegacyProtocolVersion
            ? new ServerUdpPacketChannel(SessionId, SessionKey, TrafficMeter,
                isLegacy: ProtocolVersion < UdpDatagram.MinProtocolVersion)
            : null;

        // Tunnel; a send limit paces its packets. Its MTU never exceeds what the UDP channel carries in one datagram,
        // as the tunnel may move its packets onto it at any time
        var tunnelOptions = new TunnelOptions {
            MaxPacketChannelCount = options.MaxPacketChannelCountValue,
            Mtu = Math.Min(TransportDefaults.MtuClient, extraData.Mtu),
            UdpChannel = UdpChannel,
            StreamForwardingIdleTimeout = options.TcpIdleTimeoutValue
        };

        Tunnel = TrafficMeter.MaxSpeed.Sent > 0
            ? new ThrottledTunnel(tunnelOptions, TrafficMeter)
            : new Tunnel(tunnelOptions);

        Tunnel.PacketReceived += Tunnel_PacketReceived;
    }


    public Traffic UnreportedTraffic {
        get {
            // Intentionally Reversed: sending to tunnel means receiving form client,
            // Intentionally Reversed: receiving from tunnel means sending for client
            var traffic = TrafficMeter.NetworkTraffic - _prevTraffic;
            return new Traffic {
                Sent = traffic.Received,
                Received = traffic.Sent
            };
        }
    }

    public Traffic TakeUnreportedTraffic()
    {
        lock (_stateLock) {
            // one read of the meter for both: bytes counted between two reads would never be reported
            var meterTraffic = TrafficMeter.NetworkTraffic;
            var traffic = meterTraffic - _prevTraffic;
            _prevTraffic = meterTraffic;
            LastReportTime = FastDateTime.UtcNow;

            // Intentionally Reversed, as in UnreportedTraffic
            return new Traffic {
                Sent = traffic.Received,
                Received = traffic.Sent
            };
        }
    }

    // closes an open session from the server's side: the first close wins, the server's or the access manager's
    internal bool TryClose(SessionErrorCode errorCode)
    {
        lock (_stateLock) {
            if (Response.ErrorCode != SessionErrorCode.Ok)
                return false;

            Response.ErrorCode = errorCode;
            return true;
        }
    }

    // checked under the same lock as a reply, which may have extended the time or closed the session meanwhile
    internal bool TryExpire(DateTime utcNow)
    {
        lock (_stateLock) {
            var expirationTime = Response.AccessUsage?.ExpirationTime;
            if (Response.ErrorCode != SessionErrorCode.Ok || expirationTime == null || expirationTime >= utcNow)
                return false;

            Response.ErrorCode = SessionErrorCode.SessionExpired;
            return true;
        }
    }

    // a closed session keeps its code: a reply to a request sent before the close cannot reopen it. A reply that
    // leaves it open is stale if its request went before the applied one's, as a status upload's that crossed an ad;
    // a close always applies, since the access managers close for good. An extension's refused ad closes nothing:
    // the app keeps its session on that code, so the session goes on with the time it has
    internal bool ApplyResponse(SessionResponse sessionResponse, long requestTimestamp)
    {
        lock (_stateLock) {
            if (Response.ErrorCode != SessionErrorCode.Ok ||
                sessionResponse.ErrorCode == SessionErrorCode.RewardedAdRejected)
                return false;

            if (sessionResponse.ErrorCode == SessionErrorCode.Ok && requestTimestamp < _responseRequestTimestamp)
                return false;

            Response = sessionResponse;
            _responseRequestTimestamp = requestTimestamp;
            return true;
        }
    }

    // A later configuration's policy: the next packet and the next request take it, and a flow of packets meets a block
    // at its next packet. Adds the forwarded TCP channels to destinations it blocks to the caller's list, which the
    // caller closes once out of its lock. Added before anything else here may throw: no record holds them after
    internal void ApplyPolicy(SessionPolicy policy, List<IStreamForwardingChannel> blockedChannels)
    {
        if (_disposing)
            return;

        var sessionBlockedChannels = SwapPolicy(policy);
        blockedChannels.AddRange(sessionBlockedChannels);
        _netProtector.ApplyOptions(policy.NetProtectorOptions);
        foreach (var channel in sessionBlockedChannels) {
            VhLogger.Instance.LogDebug(GeneralEventId.StreamForwardingChannel,
                "Closing a StreamForwardingChannel, as its destination is blocked now. SessionId: {SessionId}, " +
                "ChannelId: {ChannelId}",
                VhLogger.FormatSessionId(SessionId), channel.ChannelId);
        }
    }

    // under the admission lock: a forwarded connect under way either finds the new policy at its add or is in the list
    // this sweeps
    private IReadOnlyList<IStreamForwardingChannel> SwapPolicy(SessionPolicy policy)
    {
        lock (_verifyRequestLock) {
            Volatile.Write(ref _policy, policy);
            return _forwardingChannels.RemoveBlocked(policy);
        }
    }

    private IpAddressValue GetClientVirtualIp(IpVersion ipVersion)
    {
        return ipVersion == IpVersion.IPv4 ? _virtualIpV4 : _virtualIpV6;
    }

    private void Forwarder_PacketsReceived(object? sender, IpPacket ipPacket)
    {
        Forwarder_PacketReceived(ipPacket);
    }

    public void Adapter_PacketReceived(object? sender, IpPacket ipPacket)
    {
        _ = sender;
        Forwarder_PacketReceived(ipPacket);
    }

    private void Forwarder_PacketReceived(IpPacket ipPacket)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        PacketLogger.LogPacket(ipPacket, "Delegating a packet to client...");
        if (Policy.NetFilter.IpMapper?.FromHost(ipPacket.Protocol, ipPacket.GetSourceEndPoint(), out var newEndPoint) == true) {
            ipPacket.SetSourceEndPoint(newEndPoint);
            ipPacket.UpdateAllChecksums();
        }

        // Tunnel is passthrough, so it just try to put packet on nested queue,
        // if the queue is full, packet will be disposed and drop
        // PacketEnqueue will dispose packets
        Tunnel.SendPacketQueued(ipPacket);
    }

    private void Tunnel_PacketReceived(object? sender, IpPacket ipPacket)
    {
        ObjectDisposedException.ThrowIf(IsDisposed, this);

        // filter requests; the version is read once, as each read decodes the packet's first byte
        var ipVersion = ipPacket.Version;
        var virtualIp = GetClientVirtualIp(ipVersion);

        // reject if packet source does not match client internal ip
        if (ipPacket.SourceAddressValue != virtualIp) {
            var ipeEndPointPair = ipPacket.GetEndPoints();
            LogTrack(ipPacket.Protocol, null, ipeEndPointPair.RemoteEndPoint.ToValue(), false, true, "NetFilter");
            _filterBadSourceReporter.Raise();
            throw new NetFilterException(
                $"Invalid tunnel packet source ip. SourceIp: {VhLogger.Format(ipPacket.SourceAddress)}");
        }

        // read once for the checks below, as each read decodes the packet; the policy too, so a configuration that comes
        // meanwhile takes the next packet whole
        var protocol = ipPacket.Protocol;
        var policy = Policy;

        // check TcpPacket, by the session's own transport
        if (!AllowTcpPacket && protocol == IpProtocol.Tcp)
            throw new NetFilterException("TcpPacket is not allowed in this session.");

        // a packet the checks below cannot read goes without an exception, as a flood would throw one for each packet
        if (!_netProtector.VerifyReadable(ipPacket)) {
            ipPacket.Dispose();
            return;
        }

        var destinationEndPoint = ipPacket.GetDestinationEndPoint();

        // the users' UDP the session does not carry, which its hello tells the client to drop itself: this stops an app
        // that ignores it, without an exception, as a flood would throw one for each packet
        if (protocol == IpProtocol.Udp && ShouldDropUdpPacket(policy, AllowTcpPacket, destinationEndPoint.Port)) {
            ipPacket.Dispose();
            return;
        }

        // filter before mapper because it supposes to filter user requests; a blocked packet goes without an
        // exception, as a flood would throw one for each packet
        if (policy.IsBlocked(protocol, destinationEndPoint)) {
            ReportBlockedDestination(protocol, destinationEndPoint);
            ipPacket.Dispose();
            return;
        }

        // Map destination
        if (policy.NetFilter.IpMapper?.ToHost(protocol, destinationEndPoint, out var newEndPoint) == true) {
            ipPacket.SetDestinationEndPoint(newEndPoint);
            ipPacket.UpdateAllChecksums();
            destinationEndPoint = newEndPoint;
        }

        // the session's own limits, on where the packet goes, as TCP forwarding's are; a packet over its limit goes
        // without an exception, as a flood would throw one for each packet
        if (!_netProtector.VerifyPacket(ipPacket, protocol, destinationEndPoint)) {
            ipPacket.Dispose();
            return;
        }

        // send by the adapter where its NAT translates the version, else by the forwarders. A session recovered by a
        // server restarted without its adapter keeps its hello's TCP-packet offer, and the forwarders refuse those
        // packets: rare, left so
        if (_vpnAdapter != null && _vpnAdapter.IsNatSupported(ipVersion) && _vpnAdapter.IsIpVersionSupported(ipVersion))
            _vpnAdapter.SendPacketQueued(ipPacket);
        else
            _forwardingManager.SendPacketQueued(ipPacket);
    }

    // DNS always passes, as on the client
    private static bool ShouldDropUdpPacket(SessionPolicy policy, bool allowTcpPacket, int destinationPort)
    {
        var allowUdpPacket = policy.AllowsUdpPacket(allowTcpPacket);
        if (allowUdpPacket && policy.AllowsQuicPacket(allowTcpPacket))
            return false;

        if (DnsPorts.IsDnsPort(destinationPort))
            return false;

        return !allowUdpPacket || destinationPort is 80 or 443;
    }

    public void LogTrack(IpProtocol protocol, IpEndPointValue? localEndPoint, IpEndPointValue? destinationEndPoint,
        bool isNewLocal, bool isNewRemote, string? result)
    {
        var trackingOptions = Policy.TrackingOptions;
        if (!trackingOptions.IsEnabled)
            return;

        if (trackingOptions is { TrackDestinationIpValue: false, TrackDestinationPortValue: false } && !isNewLocal &&
            result == null)
            return;

        if (!trackingOptions.TrackTcpValue && protocol is IpProtocol.Tcp ||
            !trackingOptions.TrackUdpValue && protocol is IpProtocol.Udp ||
            !trackingOptions.TrackIcmpValue && protocol is IpProtocol.IcmpV4 or IpProtocol.IcmpV6)
            return;

        var mode = (isNewLocal ? "L" : "") + (isNewRemote ? "R" : "");
        var localPortStr = "-";
        var destinationIpStr = "-";
        var destinationPortStr = "-";
        var netScanCount = "-";
        result ??= "Ok";

        if (localEndPoint != null)
            localPortStr = trackingOptions.TrackLocalPortValue ? localEndPoint.Value.Port.ToString() : "*";

        if (destinationEndPoint != null) {
            // A token even with the anonymizer off, unlike the client IP in the session log, which is
            // recorded as-is because tracing a connection back to whoever made it is the entire reason that
            // record exists. A destination never serves that purpose — an abuse report already names its
            // target — so all anyone needs here is to tell one destination from another.
            destinationIpStr = trackingOptions.TrackDestinationIpValue
                ? Redactor.Always.RedactIpAddress(destinationEndPoint.Value.Address)
                : "*";

            destinationPortStr = trackingOptions.TrackDestinationPortValue ? destinationEndPoint.Value.Port.ToString() : "*";
            netScanCount = _netProtector.GetNetScanBurstCount(destinationEndPoint.Value)?.ToString() ?? "*";
        }

        VhLogger.Instance.LogInformation(GeneralEventId.Track,
            "{Proto,-4}\tSessionId {SessionId}\t{Mode,-2}\tTcpCount {TcpCount,4}\tUdpCount {UdpCount,4}\tTcpWait {TcpConnectWaitCount,3}\tNetScan {NetScan,3}\t" +
            "SrcPort {SrcPort,-5}\tDstIp {DstIp,-15}\tDstPort {DstPort,-5}\t{Success,-10}",
            protocol, SessionId, mode,
            TcpChannelCount, _forwardingManager.UdpClientCount, _tcpConnectWaitCount, netScanCount,
            localPortStr, destinationIpStr, destinationPortStr, result);
    }

    // the source port the VPN adapter's NAT gave a connection, which the server never sees itself. Only where the
    // session takes the port, as its other lines do: a line without it would keep its destination alone
    internal void LogNatMapping(NatMapping mapping)
    {
        if (!Policy.TrackingOptions.TrackLocalPortValue)
            return;

        LogTrack(mapping.Protocol, localEndPoint: mapping.MappedEndPoint, destinationEndPoint: mapping.DestinationEndPoint,
            isNewLocal: true, isNewRemote: false, result: "Nat");
    }

    public async Task ProcessTcpPacketChannelRequest(TcpPacketChannelRequest request,
        IStreamConnection streamConnection, CancellationToken cancellationToken)
    {
        // manage wait count
        Interlocked.Increment(ref _tcpConnectWaitCount);
        using var autoDispose = new AutoDispose(() => Interlocked.Decrement(ref _tcpConnectWaitCount));

        // send OK reply
        await streamConnection.WriteResponseAsync(Response, cancellationToken).Vhc();

        // add channel
        VhLogger.Instance.LogDebug(GeneralEventId.PacketChannel,
            "Creating a TcpPacketChannel channel. SessionId: {SessionId}", VhLogger.FormatSessionId(SessionId));

        // the channel's connection ends with it, as the client, which never pools a packet channel's connection,
        // never sends another request on it: the channel's disposal closes the socket rather than waiting for one
        streamConnection.PreventReuse();
        var channel = new StreamPacketChannel(new StreamPacketChannelOptions {
            BufferSize = ServerTransportDefaults.StreamPacketBufferSize,
            RequestTime = request.RequestTime,
            Blocking = false,
            AutoDisposePackets = true,
            StreamConnection = streamConnection,
            ChannelId = request.ChannelId ?? request.RequestId,
            Lifespan = null,
            TrafficMeter = TrafficMeter
        });

        // The older channels the client no longer lists are closed, not disposed: each goes after its grace, so what
        // is on its way on it still arrives; after a network change they are the ones it abandoned. Only older ones,
        // as a channel the client is creating meanwhile is not listed yet. Older by the client's clock, as a request a
        // network change cut off may arrive after its replacement; a step back of that clock can still close a newer
        // channel, or keep older ones until it catches up. Left so, as rare
        if (request.ActiveChannelIds != null) {
            var inactiveChannels = Tunnel.GetPacketChannels()
                .Where(x => x.RequestTime < request.RequestTime && !request.ActiveChannelIds.Contains(x.ChannelId));

            foreach (var inactiveChannel in inactiveChannels) {
                VhLogger.Instance.LogDebug(GeneralEventId.PacketChannel,
                    "Closing an inactive PacketChannel. SessionId: {SessionId}, ChannelId: {ChannelId}",
                    VhLogger.FormatSessionId(SessionId), inactiveChannel.ChannelId);
                inactiveChannel.Close();
            }
        }

        // the client is on TCP: its earlier datagrams can no longer turn UDP back on, and UDP goes off once the channel
        // is in, so the session always has something to send on
        if (request.UdpSendSequenceNumber is { } udpSendSequenceNumber)
            UdpChannel?.ExpireBefore(udpSendSequenceNumber);

        Tunnel.AddChannel(channel, disposeIfFailed: true);
        TurnUdpOff(request.UdpSendSequenceNumber);
    }

    // A datagram of the session's: authenticated before it changes anything; a copy goes no further, and the newest
    // one turns UDP on. False for a session below the UDP protocol, or one closed meanwhile, which stays listed a while
    // with its keys gone
    internal bool ReceiveUdp(UdpChannelTransmitter listener, Memory<byte> datagram, IPEndPoint remoteEndPoint)
    {
        if (UdpChannel is not { } udpChannel)
            return false;

        try {
            var freshness = udpChannel.Receive(listener, datagram, remoteEndPoint, out var sequenceNumber);
            if (freshness == DatagramFreshness.Seen)
                return true;

            // UDP goes on before the newest datagram's packets go up, so their replies take it
            if (freshness == DatagramFreshness.Newest && !Tunnel.UseUdp)
                TurnUdpOn(udpChannel, sequenceNumber, listener);

            udpChannel.Deliver(datagram);
            return true;
        }
        catch (ObjectDisposedException) {
            return false;
        }
    }

    // A TCP request may expire the datagram and turn UDP off between its opening and this: under the switch's lock, a
    // datagram expired by then leaves UDP off, where UDP would otherwise stay on for a client on TCP
    private void TurnUdpOn(ServerUdpPacketChannel udpChannel, ulong sequenceNumber, UdpChannelTransmitter listener)
    {
        lock (_udpSwitchLock) {
            if (Tunnel.UseUdp || udpChannel.IsExpired(sequenceNumber))
                return;

            Tunnel.UseUdp = true;
            VhLogger.Instance.LogDebug(GeneralEventId.PacketChannel,
                "UdpChannel is enabled. SessionId: {SessionId}, LocalEndPoint: {LocalEndPoint}",
                VhLogger.FormatSessionId(SessionId), VhLogger.Format(listener.LocalEndPoint));
        }
    }

    // A TCP request turns UDP off, unless its client went back to UDP after it. A datagram that comes as UDP goes off
    // may find UDP still on and turn nothing on, so the check runs again once it is off
    private void TurnUdpOff(ulong? udpSendSequenceNumber)
    {
        lock (_udpSwitchLock) {
            if (!Tunnel.UseUdp || IsBackOnUdp(udpSendSequenceNumber))
                return;

            Tunnel.UseUdp = false;
            if (IsBackOnUdp(udpSendSequenceNumber)) {
                Tunnel.UseUdp = true;
                return;
            }

            VhLogger.Instance.LogDebug(GeneralEventId.PacketChannel,
                "UdpChannel is disabled. SessionId: {SessionId}", VhLogger.FormatSessionId(SessionId));
        }
    }

    private bool IsBackOnUdp(ulong? udpSendSequenceNumber)
    {
        return udpSendSequenceNumber is { } sequenceNumber && UdpChannel?.HasReceivedFrom(sequenceNumber) == true;
    }

    internal async Task ProcessSessionStatusRequest(SessionStatusRequest request, IStreamConnection streamConnection,
        CancellationToken cancellationToken)
    {
        _ = request;
        await streamConnection.DisposeAsync(Response, cancellationToken).Vhc();
    }

    internal async Task ProcessRewardedAdRequest(RewardedAdRequest request, IStreamConnection streamConnection,
        CancellationToken cancellationToken)
    {
        // it goes at once, not in the reporter's turn, where a slow status upload would use up the ad's request
        // timeout; it is stamped, so a reply to a request sent before it cannot undo it
        var requestTimestamp = Stopwatch.GetTimestamp();
        var sessionResponse = await _accessManager
            .Session_AddUsage(sessionId: SessionId, new Traffic(), adData: request.AdData, cancellationToken).Vhc();
        ApplyResponse(sessionResponse, requestTimestamp);

        // an extension's refusal goes to the ad's request alone, as the session goes on unchanged
        var reply = sessionResponse.ErrorCode == SessionErrorCode.RewardedAdRejected ? sessionResponse : Response;
        await streamConnection.DisposeAsync(reply, cancellationToken).Vhc();
    }

    internal async Task ProcessTcpForwardingChannelRequest(TcpForwardingChannelRequest request, IStreamConnection streamConnection,
        CancellationToken cancellationToken)
    {
        if (!AllowTcpForwarding)
            throw new SessionException(SessionErrorCode.GeneralError, "TcpForwarding is not allowed in this session.");

        TcpClient? tcpClientHost = null;
        IStreamConnection? tcpConnectionHost = null;
        var slotReserved = false;
        try {
            // the destination the client asked for, which a later block judges too
            var requestedEndPoint = request.DestinationEndPoint.ToValue();
            var policy = Policy;
            VerifyDestination(policy, requestedEndPoint);

            // IpMapper
            if (policy.NetFilter.IpMapper?.ToHost(IpProtocol.Tcp, requestedEndPoint, out var newEndPoint) == true) {
                request.DestinationEndPoint = newEndPoint.ToIPEndPoint();
            }

            // log with new destination
            VhLogger.Instance.LogDebug(GeneralEventId.StreamForwardingChannel,
                "Connecting to the requested endpoint. RequestedEP: {Format}",
                VhLogger.Format(request.DestinationEndPoint));

            // Apply limitation before create connection to host. It reserves a channel slot on success
            VerifyTcpForwardingChannelRequest(streamConnection, request);
            slotReserved = true;

            // a block that came since refuses it before the server dials
            policy = RecheckDestination(policy, requestedEndPoint);

            //set reuseAddress to  true to prevent error only one usage of each socket address is normally permitted
            tcpClientHost = _socketFactory.CreateTcpClient(request.DestinationEndPoint);
            VhUtils.ConfigTcpClient(tcpClientHost,
                sendBufferSize: _tcpKernelBufferSize?.Send,
                receiveBufferSize: _tcpKernelBufferSize?.Receive,
                keepAlive: true,
                noDelay: true);

            // connect to requested destination
            try {
                await tcpClientHost.ConnectAsync(request.DestinationEndPoint, cancellationToken).Vhc();
                tcpConnectionHost = _netProtector.ProtectHostConnection(new TcpStreamConnection(tcpClientHost,
                    connectionId: request.RequestId, connectionName: "host", isServer: true));
            }
            catch (Exception ex) {
                var message =
                    $"{ex.Message} RequestEndPoint: {VhLogger.Format(request.DestinationEndPoint)}, RequestId: {request.RequestId}";
                throw new SessionException(SessionErrorCode.GeneralError, message);
            }

            //tracking
            LogTrack(IpProtocol.Tcp,
                localEndPoint: tcpClientHost.TryGetLocalEndPoint()?.ToValue(),
                destinationEndPoint: request.DestinationEndPoint.ToValue(),
                isNewLocal: true, isNewRemote: true, result: null);

            // and one that came during the dial before the server tells the client it is through
            policy = RecheckDestination(policy, requestedEndPoint);

            // send response, using original cancellation token without timeout
            // ReSharper disable once PossiblyMistakenUseOfCancellationToken
            await streamConnection.WriteResponseAsync(Response, cancellationToken).Vhc();

            // add the connection
            VhLogger.Instance.LogDebug(GeneralEventId.StreamForwardingChannel, "Adding a StreamForwardingChannel.");
            var streamForwardingChannel = new StreamForwardingChannel(streamConnection.ToString()!, tcpConnectionHost, streamConnection,
                _streamForwardingBufferSize, TrafficMeter);

            // a block that came while the server answered refuses the channel, which owns both connections now
            if (!TryAddForwardingChannel(streamForwardingChannel, requestedEndPoint, policy)) {
                await streamForwardingChannel.DisposeAsync().Vhc();
                ReportBlockedDestination(IpProtocol.Tcp, requestedEndPoint);
                throw new NetFilterException(
                    $"The NetFilter blocked the destination while the server answered. DestinationIp: {VhLogger.Format(requestedEndPoint)}");
            }

            slotReserved = false;
        }
        catch {
            tcpClientHost?.Dispose();
            if (tcpConnectionHost != null)
                await tcpConnectionHost.DisposeAsync().Vhc();
            throw;
        }
        finally {
            if (slotReserved)
                Interlocked.Decrement(ref _tcpConnectWaitCount);
        }
    }

    // Swaps the reserved slot with the channel atomically, so a concurrent request can neither count this request twice
    // nor slip in through a gap and overshoot the limit. False where a policy that came since the request's last check
    // blocks the destination: under the lock a new policy's sweep takes, a block either refuses the channel here or
    // finds it listed
    private bool TryAddForwardingChannel(StreamForwardingChannel channel, IpEndPointValue requestedEndPoint,
        SessionPolicy checkedPolicy)
    {
        lock (_verifyRequestLock) {
            var policy = Policy;
            if (!ReferenceEquals(policy, checkedPolicy) && policy.IsBlocked(IpProtocol.Tcp, requestedEndPoint))
                return false;

            Tunnel.AddChannel(channel, disposeIfFailed: true);
            _forwardingChannels.Add(channel, requestedEndPoint);
            Interlocked.Decrement(ref _tcpConnectWaitCount);
            return true;
        }
    }

    // The policy now, which judges the destination again where it is not the policy the request last passed: a forward
    // that no new configuration met runs the filter once
    private SessionPolicy RecheckDestination(SessionPolicy checkedPolicy, IpEndPointValue requestedEndPoint)
    {
        var policy = Policy;
        if (!ReferenceEquals(policy, checkedPolicy))
            VerifyDestination(policy, requestedEndPoint);

        return policy;
    }

    // filter before mapper because it supposes to filter user requests
    private void VerifyDestination(SessionPolicy policy, IpEndPointValue requestedEndPoint)
    {
        if (!policy.IsBlocked(IpProtocol.Tcp, requestedEndPoint))
            return;

        ReportBlockedDestination(IpProtocol.Tcp, requestedEndPoint);
        throw new NetFilterException(
            $"Packet discarded due to the NetFilter's policies. DestinationIp: {VhLogger.Format(requestedEndPoint)}");
    }

    private void VerifyTcpForwardingChannelRequest(IStreamConnection streamConnection, TcpForwardingChannelRequest request)
    {
        lock (_verifyRequestLock) {
            // connection rate, which the TUN's connections count toward too; before NetScan, as it is the cheaper
            if (!_netProtector.TryAcquireTcpConnect()) {
                LogTrack(IpProtocol.Tcp, null, request.DestinationEndPoint.ToValue(), false, true, "MaxTcpRate");
                throw new MaxTcpConnectsPerSecondException(streamConnection.RemoteEndPoint, this, request.RequestId);
            }

            // NetScan limit
            VerifyNetScan(IpProtocol.Tcp, request.DestinationEndPoint.ToValue(), request.RequestId);

            // Channel Count limit. Pending connects hold a reserved channel slot, so count them too
            if (TcpChannelCount + _tcpConnectWaitCount >= Policy.MaxTcpChannelCount) {
                LogTrack(IpProtocol.Tcp, null, request.DestinationEndPoint.ToValue(), false, true, "MaxTcp");
                _maxTcpChannelExceptionReporter.Raise();
                throw new MaxTcpChannelException(streamConnection.RemoteEndPoint, this, request.RequestId);
            }

            // Check tcp wait limit
            if (TcpConnectWaitCount >= Policy.MaxTcpConnectWaitCount) {
                LogTrack(IpProtocol.Tcp, null, request.DestinationEndPoint.ToValue(), false, true, "MaxTcpWait");
                _maxTcpConnectWaitExceptionReporter.Raise();
                throw new MaxTcpConnectWaitException(streamConnection.RemoteEndPoint, this,
                    request.RequestId);
            }

            // passed all limits; reserve a channel slot until the channel is added or the request fails
            Interlocked.Increment(ref _tcpConnectWaitCount);
        }
    }

    // the reporter counts every block, and only the first since its last report gets a line of its own: a line for
    // each would flood the log, and the count alone would not say which rule a session hit
    private void ReportBlockedDestination(IpProtocol protocol, IpEndPointValue destinationEndPoint)
    {
        LogTrack(protocol, null, destinationEndPoint, false, true, "NetFilter");
        if (_filterBlockDestinationReporter.Raise())
            VhLogger.Instance.LogInformation(GeneralEventId.NetProtect,
                "A destination has been blocked by the NetFilter. SessionId: {SessionId}, Protocol: {Protocol}, " +
                "DstIp: {DstIp}, DstPort: {DstPort}",
                SessionId, protocol, Redactor.Always.RedactIpAddress(destinationEndPoint.Address), destinationEndPoint.Port);
    }

    private void VerifyNetScan(IpProtocol protocol, IpEndPointValue remoteEndPoint, string requestId)
    {
        if (_netProtector.VerifyNetScan(remoteEndPoint))
            return;

        LogTrack(protocol, null, remoteEndPoint, false, true, "NetScan");
        throw new NetScanException(remoteEndPoint.ToIPEndPoint(), this, requestId);
    }

    public void Dispose()
    {
        // its own guard: a cleanup's close and the manager's may come at once; IsDisposed is set only at the end
        if (Interlocked.Exchange(ref _disposing, true)) return;

        _forwardingManager.PacketReceived -= Forwarder_PacketsReceived;
        _forwardingManager.Dispose();
        Tunnel.PacketReceived -= Tunnel_PacketReceived;
        Tunnel.Dispose();
        TrafficMeter.Dispose();
        _maxTcpChannelExceptionReporter.Dispose();
        _maxTcpConnectWaitExceptionReporter.Dispose();
        _filterBlockDestinationReporter.Dispose();
        _filterBadSourceReporter.Dispose();
        _netProtector.Dispose();

        // if there is no reason it is temporary
        var reason = "Cleanup";
        if (Response.ErrorCode != SessionErrorCode.Ok)
            reason = Response.ErrorCode == SessionErrorCode.SessionClosed ? "User" : "Access";

        // Report removing session
        VhLogger.Instance.LogInformation(GeneralEventId.SessionTrack,
            "SessionId: {SessionId-5}\t{Mode,-5}\tActor: {Actor,-7}\tSuppressBy: {SuppressedBy,-8}\tErrorCode: {ErrorCode,-20}\tMessage: {message}",
            SessionId, "Close", reason, Response.SuppressedBy, Response.ErrorCode,
            Response.ErrorMessage ?? "None");

        // it must be ended to let manager know that session is disposed and finish all tasks
        DisposedTime = DateTime.UtcNow;
    }

    private class PacketForwarderCallbacks(Session session) : IPacketForwarderCallbacks
    {
        public void OnConnectionRequested(IpProtocol protocolType, IpEndPointValue remoteEndPoint)
        {
            session.VerifyNetScan(protocolType, remoteEndPoint, "OnNewRemoteEndPoint");
        }

        public void OnConnectionEstablished(IpProtocol protocolType, IpEndPointValue? localEndPoint,
            IpEndPointValue remoteEndPoint,
            bool isNewLocalEndPoint, bool isNewRemoteEndPoint)
        {
            session.LogTrack(protocolType, localEndPoint, remoteEndPoint, isNewLocalEndPoint,
                isNewRemoteEndPoint, null);
        }
    }

    private class NetProtectorCallbacks(Session session) : INetProtectorCallbacks
    {
        public void OnBitTorrentBlocked(IpProtocol protocol, IpEndPointValue destinationEndPoint)
        {
            session.LogTrack(protocol, null, destinationEndPoint, false, true, "BitTorrent");
        }
    }
}
