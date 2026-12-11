namespace VpnHood.AppLogic.Api.WebHost.Listeners;

internal interface IWebHostWatchdogTarget
{
    Task CheckListeners(CancellationToken cancellationToken);
}
