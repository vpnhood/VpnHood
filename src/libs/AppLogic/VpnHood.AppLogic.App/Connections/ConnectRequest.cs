using VpnHood.AppLogic.Api.App;

namespace VpnHood.AppLogic.App.Connections;

// What a connect asks for, with what its options leave out filled in
internal sealed record ConnectRequest
{
    public required Guid VpnProfileId { get; init; }
    public required string? ServerLocation { get; init; } // null where the VPN profile has none
    public required ConnectPlanId PlanId { get; init; }
}
