namespace VpnHood.AppLogic.Api.WebHost.Listeners;

internal enum WebHostRecovery
{
    None,
    RetryStart,
    FollowAddresses,
    Repair
}
