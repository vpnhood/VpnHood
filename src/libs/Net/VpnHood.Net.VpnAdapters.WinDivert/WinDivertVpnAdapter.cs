using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Logging;
using SharpPcap;
using SharpPcap.WinDivert;
using VpnHood.Net.Packets;
using VpnHood.Net.Packets.Extensions;
using VpnHood.Net.Toolkit.Collections;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Net.VpnAdapters.Abstractions;

namespace VpnHood.Net.VpnAdapters.WinDivert;

/// <summary>
/// Provides a Windows VPN adapter on WinDivert, a packet capture driver, with no interface of its own: it takes the
/// host's outbound packets to the routed networks before they leave, and puts the VPN's packets back in as inbound.
/// </summary>
/// <param name="adapterSettings">The adapter's settings.</param>
/// <remarks>
/// <para>
/// It serves tests and debugging; a Windows app runs on <c>WinTunVpnAdapter</c>. A captured packet's source becomes
/// the adapter's virtual address, and a packet the VPN sends back goes in as inbound, addressed to the host's primary
/// address. The host's DNS settings stay as they are: with <see cref="WinDivertVpnAdapterSettings.SimulateDns"/>,
/// every outbound UDP packet to port 53, wherever it goes, is captured too, but loopback ones and those of
/// <see cref="ProtectedTtl"/>, and sent to one of the adapter's DNS servers of its IP version, if it has one; an answer
/// comes back from the address its query was sent to, while that is kept.
/// </para>
/// <para>
/// It runs as an administrator only, on x64 Windows in an x64 process: the first start in a process installs the
/// WinDivert DLL and driver it carries into a protected folder of their own under Common Files, or takes the ones
/// installed there, and the driver stays loaded until a reboot or until someone stops it. A socket is kept out of the
/// capture by its TTL, <see cref="ProtectedTtl"/>. It has no NAT, no app filter and no interface, so no address, MTU,
/// metric or session name of its own: the virtual address only rewrites the captured packets. It writes no packet
/// before it has captured one, whose header the written packets reuse.
/// </para>
/// </remarks>
/// <exception cref="ArgumentOutOfRangeException">
/// The settings' blocking timeout is negative or too long, or their queue capacity is not above zero.
/// </exception>
public class WinDivertVpnAdapter(WinDivertVpnAdapterSettings adapterSettings) :
    TunVpnAdapter(adapterSettings)
{
    private static readonly Lock WinDivertDllLock = new();
    private static readonly Lock WinDivertOpenLock = new();
    private static IntPtr _winDivertDll; // the one WinDivert.dll of the process, once loaded

    // AdapterOpen is atomic against AdapterClose and AdapterRemove: a stop during the open would find no handle
    // yet and drop the device, and the handle the open then made would hold the host's matching traffic unread
    private readonly Lock _deviceLock = new();
    private WinDivertDevice? _device;
    private WinDivertHeader? _lastCaptureHeader;
    private readonly List<IpNetwork> _includeIpNetworks = [];
    private IReadOnlyList<IPAddress> _dnsServers = [];

    // Where each DNS query was sent to, for its answer, by the query's source port and ID: one socket may ask
    // several servers, and by its port alone the latest query's server answered for them all
    private readonly TimeoutDictionary<uint, TimeoutItem<IPAddress>>
        _lastDnsServersV4 = new(TimeSpan.FromSeconds(30));

    private readonly TimeoutDictionary<uint, TimeoutItem<IPAddress>>
        _lastDnsServersV6 = new(TimeSpan.FromSeconds(30));

    private readonly bool _excludeLocalNetwork = adapterSettings.ExcludeLocalNetwork;
    private readonly bool _simulateDns = adapterSettings.SimulateDns;

    /// <summary>
    /// The TTL, or IPv6 hop limit, that marks a protected socket's packets, which the capture leaves alone: 111.
    /// </summary>
    public const short ProtectedTtl = 111;

    /// <inheritdoc/>
    /// <value>Always <see langword="false"/>.</value>
    public override bool IsAppFilterSupported => false;

    /// <inheritdoc/>
    /// <value>Always <see langword="false"/>: a socket is protected by its TTL.</value>
    protected override bool IsSocketProtectedByBind => false;

    /// <inheritdoc/>
    /// <returns>Always <see langword="false"/>.</returns>
    public override bool IsNatSupported(IpVersion ipVersion) => false;

    /// <inheritdoc/>
    /// <value>Always <see langword="null"/>: there is no app filter.</value>
    protected override string? AppPackageId => null;

    /// <inheritdoc/>
    /// <value>Always <see langword="false"/>.</value>
    protected override bool RestartAfterNetworkAddressChanged => false;

    /// <inheritdoc/>
    /// <value>Always <see langword="false"/>: there is no interface to check.</value>
    protected override bool CheckAdapterInterfaceAfterNetworkChanged => false;

    /// <inheritdoc/>
    /// <remarks>
    /// There is no interface to make: the first start in a process loads WinDivert, installing it first where needed.
    /// </remarks>
    /// <exception cref="PlatformNotSupportedException">
    /// The OS is not x64 Windows, or the process is not x64.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// The process is not an administrator's, or Common Files or the install folder is a link or one others than
    /// administrators may change, so WinDivert cannot be installed.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The package's WinDivert files are missing, or the installed ones are not the ones the package carries, are
    /// links, or are files others than administrators may change.
    /// </exception>
    protected override Task AdapterAdd(CancellationToken cancellationToken)
    {
        LoadWinDivertDll();

        // initialize devices
        _device = new WinDivertDevice { Flags = 0 };

        // clean old configs; the last run's capture header too, which names the interface of that run's network
        _includeIpNetworks.Clear();
        _lastCaptureHeader = null;
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    /// <remarks>It closes and releases the capture.</remarks>
    protected override Task AdapterRemove(CancellationToken cancellationToken)
    {
        lock (_deviceLock) {
            CloseDevice();

            // SharpPcap's dispose closes the device again, which throws as the close does
            _device.TryDispose(LogLevel.Warning);
            _device = null;
        }

        return Task.CompletedTask;
    }

    private static string Ip(IpRange ipRange)
    {
        return ipRange.AddressFamily == AddressFamily.InterNetworkV6 ? "ipv6" : "ip";
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It opens the capture of the host's outbound packets, but loopback ones and those of <see cref="ProtectedTtl"/>:
    /// those to the routes' networks, less the local networks with
    /// <see cref="WinDivertVpnAdapterSettings.ExcludeLocalNetwork"/>, and, with
    /// <see cref="WinDivertVpnAdapterSettings.SimulateDns"/>, every UDP packet to port 53, local or not, and with
    /// <see cref="VpnAdapterOptions.UseExclusiveDns"/> too, every TCP packet to port 53, which goes on through the
    /// tunnel as it is. The first open loads WinDivert's driver.
    /// </remarks>
    /// <exception cref="InvalidOperationException">A stop removed the capture while the start was under way.</exception>
    /// <exception cref="PcapException">WinDivert could not open the capture; the message has Windows' error.</exception>
    // No words of its own for a process that is no administrator's: AdapterAdd has refused it by then
    protected override Task AdapterOpen(CancellationToken cancellationToken)
    {
        var ipRanges = _includeIpNetworks.ToIpRanges();
        if (_excludeLocalNetwork)
            ipRanges = ipRanges.Exclude(IpNetwork.LocalNetworks.ToIpRanges());

        var filter = BuildCaptureFilter(ipRanges, _simulateDns, UseExclusiveDns);
        lock (_deviceLock) {
            if (_device == null)
                throw new InvalidOperationException("Could not open WinDivert. The device has been removed.");

            _device.Filter = filter;

            // One open at a time in the process: with the driver not loaded, the first open installs and
            // starts it, and a second that found none meanwhile fails to start it again (error 1058). Two
            // processes opening at that moment still can; left so: a reconnect opens the running driver
            lock (WinDivertOpenLock)
                _device.Open(new DeviceConfiguration());
        }

        return Task.CompletedTask;
    }

    // The capture's filter: the host's outbound packets to the routes, but loopback ones and those of the protected
    // TTL; with DNS simulated, every UDP query, local or not, and with exclusive DNS too, every TCP one, which went
    // around the tunnel to a resolver the routes leave out, as a local network's
    internal static string BuildCaptureFilter(IpRangeOrderedList ipRanges, bool simulateDns, bool useExclusiveDns)
    {
        var dnsPhrase = !simulateDns ? "false"
            : useExclusiveDns ? "(udp.DstPort==53 or tcp.DstPort==53)"
            : "(udp.DstPort==53)";

        var filter = $"(ip.TTL!={ProtectedTtl} or ipv6.HopLimit!={ProtectedTtl}) and " +
                     $"outbound and !loopback and " +
                     $"({dnsPhrase} or {BuildRoutesPhrase(ipRanges)})";

        return filter.Replace("ipv6.DstAddr>=::", "ipv6"); // WinDivert bug
    }

    // The routes' part of the capture's filter. No route at all is "false", never an empty "()", which WinDivert
    // refuses: routes that the local networks take whole leave nothing to capture, and the adapter still starts.
    private static string BuildRoutesPhrase(IpRangeOrderedList ipRanges)
    {
        if (ipRanges.IsAll())
            return "true";

        if (ipRanges.Count == 0)
            return "false";

        var phrases = ipRanges.Select(x => x.FirstIpAddress.Equals(x.LastIpAddress)
            ? $"{Ip(x)}.DstAddr=={x.FirstIpAddress}"
            : $"({Ip(x)}.DstAddr>={x.FirstIpAddress} and {Ip(x)}.DstAddr<={x.LastIpAddress})");
        return $"({string.Join(" or ", phrases)})";
    }

    /// <inheritdoc/>
    /// <remarks>A failure to close the capture is logged, not thrown.</remarks>
    protected override Task AdapterClose(CancellationToken cancellationToken)
    {
        CloseDevice();
        return Task.CompletedTask;
    }

    // SharpPcap throws when the handle's close fails; the adapter's removal goes on all the same
    private void CloseDevice()
    {
        lock (_deviceLock)
            VhInvoker.TryInvoke("close the WinDivert device", LogLevel.Warning, () => _device?.Close());
    }


    /// <inheritdoc/>
    /// <remarks>
    /// It keeps the servers for <see cref="WinDivertVpnAdapterSettings.SimulateDns"/>; the host's own DNS settings stay
    /// as they are.
    /// </remarks>
    protected override Task SetDnsServers(IReadOnlyList<IPAddress> dnsServers, CancellationToken cancellationToken)
    {
        _dnsServers = [.. dnsServers];
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    /// <remarks>It adds the network to the capture, which the open then makes.</remarks>
    protected override Task AddRoute(IpNetwork ipNetwork, CancellationToken cancellationToken)
    {
        _includeIpNetworks.Add(ipNetwork);
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    /// <exception cref="NotSupportedException">Always: there is no app filter.</exception>
    protected override Task SetAllowedApps(IEnumerable<string> packageIds, CancellationToken cancellationToken) =>
        throw new NotSupportedException("App filtering is not supported on WinDivert.");

    /// <inheritdoc/>
    /// <exception cref="NotSupportedException">Always: there is no app filter.</exception>
    protected override Task SetDisallowedApps(IEnumerable<string> packageIds, CancellationToken cancellationToken) =>
        throw new NotSupportedException("App filtering is not supported on WinDivert.");

    /// <inheritdoc/>
    /// <remarks>It does nothing: there is no interface.</remarks>
    protected override Task AddAddress(IpNetwork ipNetwork, CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    /// <remarks>It does nothing: there is no interface.</remarks>
    protected override Task SetMetric(int metric, bool ipV4, bool ipV6, CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    /// <remarks>It does nothing: there is no interface.</remarks>
    protected override Task SetSessionName(string sessionName, CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    /// <exception cref="NotSupportedException">Always: there is no NAT.</exception>
    protected override Task AddNat(IpNetwork ipNetwork, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("NAT is not supported on WinDivert.");
    }

    /// <inheritdoc/>
    /// <remarks>It does nothing: there is no interface MTU to set.</remarks>
    protected override Task SetMtu(int mtu, bool ipV4, bool ipV6, CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    /// <summary>Not used: the adapter reads with <see cref="ReadPacket(int)"/>, which WinDivert sizes.</summary>
    /// <param name="buffer">Not used.</param>
    /// <returns>Never returns.</returns>
    /// <exception cref="InvalidOperationException">Always.</exception>
    protected override int ReadPacket(byte[] buffer)
    {
        throw new InvalidOperationException(
            "ReadPacket with buffer should not be called when ReadPacket has the override.");
    }

    /// <summary>
    /// Blocks until WinDivert captures a packet, then returns it as <see cref="ProcessReadPacket"/> rewrites it.
    /// </summary>
    /// <param name="mtu">Not used: WinDivert sizes the packet.</param>
    /// <returns>The packet, which owns its bytes; never <see langword="null"/>.</returns>
    /// <exception cref="InvalidOperationException">
    /// The capture is not made, or WinDivert gave no packet, as after the capture closed.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The captured bytes are no valid IP packet, or its payload is invalid for its protocol, which the rewrite's
    /// checksums read.
    /// </exception>
    protected override IpPacket ReadPacket(int mtu)
    {
        var device = _device ?? throw new InvalidOperationException("Device is not initialized.");

        // a blocking read gives a packet or fails: any other status is an error for the reader to count, as
        // a null would loop at once, uncounted (ERROR_NO_DATA after a shutdown of the handle would spin it)
        var status = device.GetNextPacket(out var packetCapture);
        if (status != GetPacketStatus.PacketRead)
            throw new InvalidOperationException($"Could not read from WinDivert. Status: {status}");

        // Of the capture that is open now alone: a reader of the last run that is still here after a stop and the
        // next start would put back the header that start cleared, and the new run would write by the old one's
        // interface
        if (!ReferenceEquals(device, _device))
            throw new InvalidOperationException("The capture this packet was read from has been closed.");

        _lastCaptureHeader = (WinDivertHeader)packetCapture.Header;
        var rawPacket = packetCapture.GetPacket();
        var ipPacket = PacketBuilder.Attach(rawPacket.Data);

        ProcessReadPacket(ipPacket);
        return ipPacket;
    }

    /// <summary>
    /// Keeps a socket's traffic out of the capture by binding it to any address and giving it <see cref="ProtectedTtl"/>.
    /// Call it before the socket is bound or connected.
    /// </summary>
    /// <param name="socket">The socket, not bound yet.</param>
    /// <returns>Always <see langword="true"/>.</returns>
    /// <exception cref="SocketException">The socket could not be bound, as when it is bound already.</exception>
    /// <exception cref="ObjectDisposedException">The socket is closed.</exception>
    public override bool ProtectSocket(Socket socket)
    {
        var ipAddress = socket.AddressFamily.IsV4 ? IPAddress.Any : IPAddress.IPv6Any;
        socket.Bind(new IPEndPoint(ipAddress, 0));
        socket.Ttl = ProtectedTtl;
        return true;
    }

    /// <summary>
    /// Keeps a socket's traffic out of the capture, as <see cref="ProtectSocket(Socket)"/> does: the remote address does
    /// not matter, loopback included. Call it before the socket is bound or connected.
    /// </summary>
    /// <param name="socket">The socket, not bound yet.</param>
    /// <param name="ipAddress">Not used.</param>
    /// <returns>Always <see langword="true"/>.</returns>
    /// <exception cref="SocketException">The socket could not be bound, as when it is bound already.</exception>
    /// <exception cref="ObjectDisposedException">The socket is closed.</exception>
    public override bool ProtectSocket(Socket socket, IPAddress ipAddress)
    {
        // WinDivert protection is done purely by the TTL marker (the capture filter excludes
        // ProtectedTtl), not by binding to a specific adapter IP. Route the same way as the
        // single-argument overload so both paths are consistent and the return value is truthful.
        return ProtectSocket(socket);
    }

    /// <summary>
    /// Rewrites a captured packet for the VPN: its source becomes the adapter's virtual address of its IP version, and,
    /// with <see cref="WinDivertVpnAdapterSettings.SimulateDns"/>, a DNS query's destination one of the adapter's DNS
    /// servers of that version, chosen at random, if it has one.
    /// </summary>
    /// <param name="ipPacket">The packet, changed in place, with its checksums updated.</param>
    /// <remarks>
    /// A packet of an IP version the adapter has no virtual address of keeps its source. A query's destination is kept
    /// for its answer by its IP version, source port and query ID, the latest for each, until 30 seconds pass with no
    /// query or answer using it. A fragment keeps its destination: it holds only a piece of its UDP packet. Its source
    /// changes as any packet's, and the checksum of its datagram, which the first fragment holds, takes that change.
    /// </remarks>
    /// <exception cref="ArgumentException">
    /// The packet's payload is invalid for its protocol, which the rewrite's checksums read.
    /// </exception>
    protected virtual void ProcessReadPacket(IpPacket ipPacket)
    {
        // simulate adapter network
        SimulateAdapterNetwork(ipPacket, true);

        // simulate dns servers
        SimulateDnsServers(ipPacket, true);
    }


    /// <summary>
    /// Writes one packet to the host as inbound, and blocks until WinDivert takes it: its destination becomes the host's
    /// primary address and, with <see cref="WinDivertVpnAdapterSettings.SimulateDns"/>, a DNS answer's source becomes the
    /// address its query was sent to, while that is kept.
    /// </summary>
    /// <param name="ipPacket">The packet, changed in place, with its checksums updated.</param>
    /// <returns>Always <see langword="true"/>.</returns>
    /// <exception cref="InvalidOperationException">
    /// No packet has been captured yet, the capture is not made, or the host has no primary address of the packet's IP
    /// version.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The packet's payload is invalid for its protocol, which the rewrite's checksums read.
    /// </exception>
    protected override bool WritePacket(IpPacket ipPacket)
    {
#if DEBUG
        if (GetIpNetwork(ipPacket.Version)?.Contains(ipPacket.DestinationAddress) is null or false)
            throw new NotSupportedException("This adapter can not send packets outside of its network.");
#endif

        // simulate adapter network
        SimulateAdapterNetwork(ipPacket, false);

        // simulate dns servers
        SimulateDnsServers(ipPacket, false);

        // Write packet
        WritePacketToAdapter(ipPacket, false);
        return true;
    }

    /// <summary>
    /// Writes a packet to WinDivert as it is, with the header of the last packet captured, whose interface WinDivert
    /// uses for an inbound packet.
    /// </summary>
    /// <param name="ipPacket">The packet.</param>
    /// <param name="outbound">
    /// <see langword="true"/> to send it out from the host; <see langword="false"/> to deliver it to the host as
    /// inbound.
    /// </param>
    /// <exception cref="InvalidOperationException">No packet has been captured yet, or the capture is not made.</exception>
    protected void WritePacketToAdapter(IpPacket ipPacket, bool outbound)
    {
        // Snapshot the last capture header into a local. The reader thread can reassign
        // _lastCaptureHeader between our flag-set and the send below; without the snapshot we could set
        // the flag on one header object but hand a different (freshly captured, Outbound) header to
        // SendPacket, reinjecting with the wrong direction/interface.
        var captureHeader = _lastCaptureHeader
            ?? throw new InvalidOperationException("Could not send any data without receiving a packet.");

        if (_device == null)
            throw new InvalidOperationException("Device is not initialized.");

        // send by a device
        captureHeader.Flags = outbound ? WinDivertPacketFlags.Outbound : 0;
        _device.SendPacket(ipPacket.Buffer.Span, captureHeader);
    }

    /// <inheritdoc/>
    /// <remarks>It does nothing: the read itself blocks.</remarks>
    protected override void WaitForTunRead()
    {
    }

    /// <inheritdoc/>
    /// <remarks>It does nothing: the write itself blocks.</remarks>
    protected override void WaitForTunWrite()
    {
    }

    private void SimulateAdapterNetwork(IpPacket ipPacket, bool read)
    {
        if (read) {
            var adapterIp = GetIpNetwork(ipPacket.Version)?.Prefix;
            if (adapterIp == null) {
                VhLogger.Instance.LogDebug("The arrival packet is not supported : {Packet}",
                    VhLogger.FormatIpPacket(ipPacket.ToString()));
                return;
            }

            ChangeAddress(ipPacket, source: true, adapterIp);
        }
        else {
            var primaryAdapterIp = GetPrimaryAdapterAddress(ipPacket.Version);
            if (primaryAdapterIp == null)
                throw new InvalidOperationException("Could not send packet to inbound. there is no internal IP.");

            ChangeAddress(ipPacket, source: false, primaryAdapterIp);
        }
    }

    // A fragment's payload checksum covers its whole datagram, so it cannot be computed again: the fragment that
    // holds it takes the address's change alone, or the datagram put together at the far end fails its checksum
    private static void ChangeAddress(IpPacket ipPacket, bool source, IPAddress address)
    {
        Span<byte> oldAddress = stackalloc byte[16];
        var currentAddress = source ? ipPacket.SourceAddressSpan : ipPacket.DestinationAddressSpan;
        oldAddress = oldAddress[..currentAddress.Length];
        currentAddress.CopyTo(oldAddress);

        if (source)
            ipPacket.SourceAddress = address;
        else
            ipPacket.DestinationAddress = address;

        ipPacket.UpdateAllChecksums();
        if (ipPacket.IsFragment)
            ipPacket.UpdatePayloadChecksum(oldAddress,
                source ? ipPacket.SourceAddressSpan : ipPacket.DestinationAddressSpan);
    }

    // internal, for the tests: a capture with SimulateDns takes every DNS query of the machine, which no test may
    internal void SimulateDnsServers(IpPacket ipPacket, bool read)
    {
        if (!_simulateDns)
            return;

        // Only rewrite when we actually have DNS servers to redirect to; otherwise there is nothing to
        // simulate (the read branch below needs a non-empty pool to pick a target from). A fragment passes as it
        // is: it holds only a piece of its UDP packet, which cannot be taken apart, and refusing it failed every
        // fragment of any UDP traffic.
        if (ipPacket.Protocol != IpProtocol.Udp || ipPacket.IsFragment || !_dnsServers.Any())
            return;

        var udpPacket = ipPacket.ExtractUdp();
        var lastDnsServers = ipPacket.Version == IpVersion.IPv4 ? _lastDnsServersV4 : _lastDnsServersV6;

        if (read) {
            // check if the packet is a dns query
            if (udpPacket.DestinationPort != 53)
                return;

            // update the last dns server
            lastDnsServers.AddOrUpdate(GetDnsQueryKey(udpPacket.SourcePort, udpPacket),
                new TimeoutItem<IPAddress>(ipPacket.DestinationAddress));

            // select a random dns server by matching its ip version
            var filteredDnsServers = _dnsServers
                .Where(dns => dns.AddressFamily == ipPacket.SourceAddress.AddressFamily)
                .ToArray();

            // select a random dns server
            var dnsServer = filteredDnsServers.Length > 0
                ? filteredDnsServers[Random.Shared.Next(filteredDnsServers.Length)]
                : null;

            // update the dns server
            if (dnsServer != null) {
                ipPacket.DestinationAddress = dnsServer;
                ipPacket.UpdateAllChecksums();
            }
        }
        else {
            // check if the packet is a dns response
            if (udpPacket.SourcePort != 53)
                return;

            // update the last dns server
            if (lastDnsServers.TryGetValue(GetDnsQueryKey(udpPacket.DestinationPort, udpPacket), out var dnsServer))
                ipPacket.SourceAddress = dnsServer.Value;

            ipPacket.UpdateAllChecksums();
        }
    }

    // The asker's port with the query's ID, a DNS message's first two bytes, which its answer repeats
    private static uint GetDnsQueryKey(ushort clientPort, UdpPacket udpPacket)
    {
        var payload = udpPacket.Payload.Span;
        var queryId = payload.Length >= 2 ? BinaryPrimitives.ReadUInt16BigEndian(payload) : (ushort)0;
        return ((uint)clientPort << 16) | queryId;
    }


    // The embedded DLL and driver, installed into a protected folder of their own under Common Files: the
    // DLL starts the driver from the file beside it, which then stays in use until a reboot or
    // "sc stop WinDivert", and there blocks no app's update or cleanup. A driver already running is used
    // as it is, wherever it came from; it is shared, so never stopped here. SharpPcap's imports bind to
    // this module by name: they are its own, so no resolver of ours ties them.
    private static void LoadWinDivertDll()
    {
        lock (WinDivertDllLock) {
            if (_winDivertDll != IntPtr.Zero)
                return;

            // a driver matches Windows itself, not only the process, and this one is x64 only
            if (!OperatingSystem.IsWindows() || RuntimeInformation.OSArchitecture != Architecture.X64 ||
                RuntimeInformation.ProcessArchitecture != Architecture.X64)
                throw new PlatformNotSupportedException("WinDivert runs on x64 Windows, in an x64 process, only.");

            using var dllResource = OpenResource("WinDivert.dll");
            using var driverResource = OpenResource("WinDivert64.sys");
            var folderPath = WindowsCommonFiles.Install("WinDivert-x64", new Dictionary<string, Stream> {
                ["WinDivert.dll"] = dllResource,
                ["WinDivert64.sys"] = driverResource
            });

            _winDivertDll = NativeLibrary.Load(Path.Combine(folderPath, "WinDivert.dll"),
                typeof(WinDivertVpnAdapter).Assembly,
                DllImportSearchPath.System32 | DllImportSearchPath.UseDllDirectoryForDependencies);
        }
    }

    private static Stream OpenResource(string name)
    {
        return typeof(WinDivertVpnAdapter).Assembly.GetManifestResourceStream(name) ??
               throw new InvalidOperationException($"The embedded {name} is missing.");
    }

    /// <inheritdoc/>
    /// <remarks>It also releases the DNS queries' destinations kept for their answers.</remarks>
    protected override void DisposeManaged()
    {
        _lastDnsServersV4.Dispose();
        _lastDnsServersV6.Dispose();

        base.DisposeManaged();
    }
}