using System.Net;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Packets;
using VpnHood.Net.Packets.Extensions;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.PacketTransports;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Sockets;
using VpnHood.Core.Tunneling;
using VpnHood.Core.Tunneling.Forwarding;
using VpnHood.Core.Tunneling.Sockets;
using VpnHood.Net.VpnAdapters.Abstractions;
using VpnHood.Core.Common.Configuration;

namespace VpnHood.Test.Providers;

public class TestUdpServerVpnAdapter : PacketTransport, IVpnAdapter, IPacketForwarderCallbacks
{
    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private readonly UdpForwarderPool _forwarderPool;
    public IPAddress? VirtualIp { get; set; }

    public TestUdpServerVpnAdapter()
        : base(new PacketTransportOptions {
            Blocking = false,
            AutoDisposePackets = true
        })
    {
        _forwarderPool = new UdpForwarderPool(new UdpForwarderPoolOptions {
            SocketFactory = new BindingSocketFactory(new SystemSocketFactory()),
            PacketForwarderCallbacks = this,
            UdpTimeout = TransportDefaults.UdpTimeout,
            MaxClientCount = TransportDefaults.MaxUdpClientCount,
            PacketQueueCapacity = TransportDefaults.PacketForwardingQueueCapacity,
            BufferSize = null,
            LogScope = null
        });
        _forwarderPool.PacketReceived += Forwarder_PacketReceived;
    }

    public event EventHandler? Disposed;
    public event EventHandler? PrimaryAdapterIpChanged;
    public event EventHandler? PrimaryNetworkChanged { add { } remove { } } // never raised
    public event EventHandler<Exception>? Failed { add { } remove { } } // never raised
    public event EventHandler<VpnAdapterOptions>? Started;
    public bool IsStarted { get; private set; }
    public bool IsNatIpV6Supported { get; init; } = true; // false acts as WinNAT, which translates no IPv6
    public bool IsNatSupported(IpVersion ipVersion) => ipVersion == IpVersion.IPv4 || IsNatIpV6Supported;
    public bool CanProtectSocket => false;
    public bool ProtectSocket(Socket socket) => false;
    public bool ProtectSocket(Socket socket, IPAddress ipAddress) => false;
    public IReadOnlyList<IPAddress> GetPrimaryAdapterDnsServers() => [];
    public void FirePrimaryAdapterIpChanged()=> PrimaryAdapterIpChanged?.Invoke(this, EventArgs.Empty);

    public Task Start(VpnAdapterOptions options, CancellationToken cancellationToken)
    {
        IsStarted = true;
        Started?.Invoke(this, options);
        return Task.CompletedTask;
    }

    public Task Stop()
    {
        IsStarted = false;
        return Task.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        Dispose();
        return default;
    }

    protected override ValueTask SendPacketsAsync(IReadOnlyList<IpPacket> ipPackets)
    {
        foreach (var ipPacket in ipPackets)
            SendPacket(ipPacket);

        return default;
    }

    public void SendPacket(IpPacket ipPacket)
    {
        if (ipPacket.Protocol != IpProtocol.Udp) {
            VhLogger.Instance.LogInformation(GeneralEventId.Test, "TestTunProvider: Not Udp packet.");
            return;
        }

        ipPacket = ipPacket.Clone(); // caller will dispose the packet
        _forwarderPool.SendPacketQueued(ipPacket);
    }

    public IPAddress GetPrimaryAdapterAddress(IpVersion ipVersion)
    {
        return ipVersion == IpVersion.IPv4 ? IPAddress.Loopback : IPAddress.IPv6Loopback;
    }

    public bool IsIpVersionSupported(IpVersion ipVersion) => true;

    public void RefreshPrimaryAdapterIps()
    {
        // its addresses are the loopback's, which never move
    }

    private void Forwarder_PacketReceived(object? sender, IpPacket ipPacket)
    {
        OnPacketReceived(ipPacket);
    }

    public void OnConnectionRequested(IpProtocol protocolType, IpEndPointValue remoteEndPoint)
    {
    }

    public void OnConnectionEstablished(IpProtocol protocolType, 
        IpEndPointValue? localEndPoint, IpEndPointValue remoteEndPoint,
        bool isNewLocalEndPoint, bool isNewRemoteEndPoint)
    {
    }

    protected override void DisposeManaged()
    {
        _cancellationTokenSource.Dispose();
        _forwarderPool.Dispose();
        Disposed?.Invoke(this, EventArgs.Empty);

        base.DisposeManaged();
    }
}