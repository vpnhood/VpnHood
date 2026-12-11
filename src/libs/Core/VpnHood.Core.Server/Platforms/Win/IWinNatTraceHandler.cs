using VpnHood.Core.Server.NatMappings;

namespace VpnHood.Core.Server.Platforms.Win;

// What a WinNatTraceSession tells, on the thread that processes it
internal interface IWinNatTraceHandler
{
    void OnSessionCreated(NatMapping mapping, CancellationToken cancellationToken);
    void OnEventsLost();
}
