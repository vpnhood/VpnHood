using VpnHood.Core.Server.NatMappings;
using VpnHood.Net.Toolkit.Exceptions;
using VpnHood.Net.Toolkit.Net;

namespace VpnHood.Core.Server.Platforms.Linux;

/// <summary>
/// Watches the Linux kernel's connection tracking for new connections from given networks, and tells the source each one
/// was given by the NAT, as the Linux VPN adapter's masquerade sets up for a server.
/// </summary>
/// <remarks>
/// It listens to conntrack's events of new connections over netlink, which needs root, the <c>nf_conntrack_netlink</c>
/// module, and <c>net.netfilter.nf_conntrack_events</c> other than 0; a watch without one fails and is logged. The
/// networks must be the VPN's alone on the host: a connection of another program from the same addresses would be told
/// too.
/// </remarks>
/// <param name="sourceNetworks">The networks inside the NAT whose connections are told, such as the VPN's virtual IPs.</param>
public sealed class LinuxNatMappingWatcher(IReadOnlyList<IpNetwork> sourceNetworks)
    : NatMappingWatcher(sourceNetworks)
{
    private const int PollTimeout = 500;

    /// <inheritdoc/>
    /// <exception cref="InvalidOperationException">The kernel's conntrack events are off.</exception>
    /// <exception cref="PInvokeException">
    /// The netlink socket could not be opened or read, as for a process that is not root, or the module is missing.
    /// </exception>
    protected override void Watch(CancellationToken cancellationToken)
    {
        using var socket = ConntrackSocket.Open();
        OnWatchStarted();

        var buffer = new byte[64 * 1024];
        while (!cancellationToken.IsCancellationRequested) {
            var length = socket.Receive(buffer, PollTimeout, out var isLost);
            if (isLost)
                OnMappingsLost("The watch fell behind a burst of new connections.");

            if (length <= 0)
                continue;

            foreach (var mapping in ConntrackMessageParser.Parse(buffer.AsSpan(0, length), DateTime.UtcNow))
                OnMappingAdded(mapping, cancellationToken);
        }
    }
}
