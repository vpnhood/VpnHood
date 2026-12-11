namespace VpnHood.Core.Server.NatMappings;

// one start of a NAT mapping watch, until its stop: its own thread, its token, and whether it has marked the track log On
internal sealed class NatWatchRun
{
    public CancellationTokenSource CancellationTokenSource { get; } = new();
    public bool IsOn { get; set; }
}
