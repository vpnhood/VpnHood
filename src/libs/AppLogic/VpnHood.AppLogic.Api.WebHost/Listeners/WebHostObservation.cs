namespace VpnHood.AppLogic.Api.WebHost.Listeners;

// One look at a host's listeners under its lock, which the read of the addresses after it goes by: a follow or a retry
// applies that read only where nothing was bound, confirmed, stopped or closed since (BindCount), and a repair, judged
// on the listeners, only where they and the addresses asked for are as the look saw them (ChangeCount).
internal class WebHostObservation
{
    public required int BindCount { get; init; }
    public required int ChangeCount { get; init; }

    // the listeners as instances: a check judges these, never one that has replaced one of them since
    public required IReadOnlyList<WebServerListener> Listeners { get; init; }
    public required IReadOnlyList<WebServerListener> Dead { get; init; }
    public required WebHostRecovery Recovery { get; init; }
}
