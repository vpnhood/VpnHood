using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.App.Starlink;

/// <summary>
/// Finds the MikroTik routers on the local network through MikroTik's neighbor discovery (MNDP), as WinBox's Neighbors
/// tab does: the request goes out as an IPv4 broadcast to UDP port 5678, and each router answers with a broadcast to
/// that port.
/// </summary>
/// <remarks>
/// A router speaks MNDP only on its interfaces that discover, its LAN on the default configuration, so a device on its
/// WAN port hears nothing. A router also announces itself from time to time, which the listening hears too.
/// </remarks>
internal static class MndpDiscovery
{
    /// <summary>
    /// Listens for the routers' answers for <see cref="MndpOptions.Duration"/>, asking again at each
    /// <see cref="MndpOptions.RequestInterval"/>, and returns the routers that answered.
    /// </summary>
    /// <param name="options">Where to listen and ask, and for how long.</param>
    /// <param name="isWanted">
    /// The router the search is for, which ends it as it answers; <see langword="null"/> to listen for the whole
    /// <see cref="MndpOptions.Duration"/>.
    /// </param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>
    /// A task whose result is each router once, by its MAC address, as it last answered, ordered by its name; none where
    /// nothing answered. A network that refuses the request, as with no Wi-Fi, leaves only the listening.
    /// </returns>
    /// <exception cref="SocketException">The port could not be opened.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public static async Task<IReadOnlyList<MndpRouter>> FindRouters(MndpOptions options,
        Func<MndpRouter, bool>? isWanted, CancellationToken cancellationToken)
    {
        using var udpClient = new UdpClient(AddressFamily.InterNetwork);
        udpClient.Client.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
        udpClient.EnableBroadcast = true;
        udpClient.Client.Bind(new IPEndPoint(IPAddress.Any, options.Port));

        var routers = new Dictionary<PhysicalAddress, MndpRouter>();
        var request = MndpPacket.CreateRequest();
        var requestEndPoints = GetRequestEndPoints(options);
        var canRequest = true;
        var nextRequestTime = TimeSpan.Zero;
        var stopwatch = Stopwatch.StartNew();
        while (stopwatch.Elapsed < options.Duration) {
            if (canRequest && stopwatch.Elapsed >= nextRequestTime) {
                canRequest = await TrySendRequest(udpClient, request, requestEndPoints, cancellationToken).Vhc();
                nextRequestTime = stopwatch.Elapsed + options.RequestInterval;
            }

            var waitEnd = canRequest && nextRequestTime < options.Duration ? nextRequestTime : options.Duration;
            var waitTime = waitEnd - stopwatch.Elapsed;
            if (waitTime <= TimeSpan.Zero)
                continue;

            if (await TryReceive(udpClient, waitTime, cancellationToken).Vhc() is not { } result ||
                MndpPacket.Parse(result.Buffer, result.RemoteEndPoint.Address) is not { } router)
                continue;

            routers[router.MacAddress] = router;
            if (isWanted?.Invoke(router) == true)
                break;
        }

        return routers.Values
            .OrderBy(x => x.Identity, StringComparer.OrdinalIgnoreCase)
            .ThenBy(x => x.IpAddress?.ToString(), StringComparer.Ordinal)
            .ToArray();
    }

    // The broadcast of each network the device is on, besides the options' own. Windows sends a 255.255.255.255 out by
    // one adapter of its choosing, often a virtual one (Hyper-V, WSL), so a router on the Wi-Fi never hears it; a
    // network's own broadcast address leaves by that network's adapter.
    private static IReadOnlyList<IPEndPoint> GetRequestEndPoints(MndpOptions options)
    {
        var endPoints = new List<IPEndPoint> { options.RequestEndPoint };
        if (!options.RequestEndPoint.Address.Equals(IPAddress.Broadcast))
            return endPoints;

        try {
            foreach (var networkInterface in NetworkInterface.GetAllNetworkInterfaces()) {
                if (networkInterface.OperationalStatus != OperationalStatus.Up ||
                    networkInterface.NetworkInterfaceType == NetworkInterfaceType.Loopback)
                    continue;

                foreach (var address in networkInterface.GetIPProperties().UnicastAddresses) {
                    if (GetBroadcastAddress(address) is { } broadcast &&
                        endPoints.All(x => !x.Address.Equals(broadcast)))
                        endPoints.Add(new IPEndPoint(broadcast, options.RequestEndPoint.Port));
                }
            }
        }
        // the networks are the system's to tell, each in its own way: whatever it fails with, the request still goes out
        catch (Exception ex) {
            VhLogger.Instance.LogDebug(ex, "MNDP could not read the networks, so it asks by 255.255.255.255 alone.");
        }

        return endPoints;
    }

    // null for an address with no broadcast: not IPv4, a single host or a pair, or a link-local one
    private static IPAddress? GetBroadcastAddress(UnicastIPAddressInformation address)
    {
        if (address.Address.AddressFamily != AddressFamily.InterNetwork || address.PrefixLength is < 1 or > 30)
            return null;

        var bytes = address.Address.GetAddressBytes();
        if (bytes[0] == 169 && bytes[1] == 254)
            return null;

        var hostMask = uint.MaxValue >> address.PrefixLength;
        for (var i = 0; i < 4; i++)
            bytes[i] |= (byte)(hostMask >> (8 * (3 - i)));

        return new IPAddress(bytes);
    }

    // false where the network refuses every request: asking again would only fail again
    private static async Task<bool> TrySendRequest(UdpClient udpClient, byte[] request,
        IReadOnlyList<IPEndPoint> endPoints, CancellationToken cancellationToken)
    {
        var isSent = false;
        foreach (var endPoint in endPoints) {
            try {
                await udpClient.SendAsync(request, endPoint, cancellationToken).Vhc();
                isSent = true;
            }
            catch (SocketException ex) {
                VhLogger.Instance.LogDebug(ex, "MNDP could not send its request. EndPoint: {EndPoint}",
                    VhLogger.Format(endPoint));
            }
        }

        return isSent;
    }

    // The next datagram within the wait, or null where the wait ends first. A reset is skipped: Windows reports it for
    // an earlier send that nothing took.
    private static async Task<UdpReceiveResult?> TryReceive(UdpClient udpClient, TimeSpan waitTime,
        CancellationToken cancellationToken)
    {
        using var waitCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        waitCts.CancelAfter(waitTime);
        try {
            return await udpClient.ReceiveAsync(waitCts.Token).Vhc();
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
            return null;
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset) {
            return null;
        }
    }
}
