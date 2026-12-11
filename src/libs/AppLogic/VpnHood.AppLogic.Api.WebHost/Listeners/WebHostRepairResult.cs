namespace VpnHood.AppLogic.Api.WebHost.Listeners;

internal enum WebHostRepairResult
{
    Overtaken, // a bind, a confirmation, a stop or the close came after the look: it changed nothing
    Done,
    Restarted // a listener came back
}
