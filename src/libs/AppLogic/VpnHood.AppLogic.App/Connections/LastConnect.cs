namespace VpnHood.AppLogic.App.Connections;

// The last connect, a person's or always on's own, as the error the app shows is that connect's. Saved with the app's
// state: a diagnose repeats it, after a restart too
internal sealed record LastConnect
{
    public required ConnectRequest Request { get; init; }
    public bool HasConnected { get; init; } // it came up, however it ended
}
