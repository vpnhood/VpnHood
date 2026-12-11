using System.Runtime.Versioning;
using VpnHood.Core.Server.NatMappings;
using VpnHood.Net.Toolkit.Exceptions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Core.Server.Platforms.Win;

/// <summary>
/// Watches Windows' NAT, WinNAT, for new connections from given networks, and tells the source each one was given, as
/// the Windows VPN adapter's NAT sets up for a server.
/// </summary>
/// <remarks>
/// It hears WinNAT's event of each session it makes, through an ETW trace session of its own, which needs administrator
/// rights; a watch without them fails and is logged. A host holds 64 trace sessions at most, and a session of the same
/// name, which a process may leave when it ends, is replaced. WinNAT translates IPv4 only. The networks must be the
/// VPN's alone on the host: a connection of another program from the same addresses would be told too.
/// </remarks>
/// <param name="traceSessionName">The name of the ETW trace session the watch makes, which no other program uses.</param>
/// <param name="sourceNetworks">The networks inside the NAT whose connections are told, such as the VPN's virtual IPs.</param>
[SupportedOSPlatform("windows")]
public sealed class WindowsNatMappingWatcher(string traceSessionName, IReadOnlyList<IpNetwork> sourceNetworks)
    : NatMappingWatcher(sourceNetworks), IWinNatTraceHandler
{
    // a run that follows a stop must not start the session of the same name before the stopped run has ended its own,
    // whose handle ETW may give the new one
    private readonly AsyncLock _traceSessionLock = new();

    /// <inheritdoc/>
    /// <exception cref="PInvokeException">
    /// The trace session could not be started, as for a process without administrator rights, or ended by itself.
    /// </exception>
    /// <exception cref="InvalidDataException">WinNAT's event of a new session was not as this watcher reads it.</exception>
    protected override void Watch(CancellationToken cancellationToken)
    {
        using var traceSessionLock = _traceSessionLock.LockAsync(cancellationToken).VhWaitSync();
        using var traceSession = WinNatTraceSession.Start(traceSessionName, this, cancellationToken);
        OnWatchStarted();
        traceSession.Process();
    }

    void IWinNatTraceHandler.OnSessionCreated(NatMapping mapping, CancellationToken cancellationToken)
    {
        OnMappingAdded(mapping, cancellationToken);
    }

    void IWinNatTraceHandler.OnEventsLost()
    {
        OnMappingsLost("ETW dropped WinNAT's events of new sessions, as the watch fell behind.");
    }
}
