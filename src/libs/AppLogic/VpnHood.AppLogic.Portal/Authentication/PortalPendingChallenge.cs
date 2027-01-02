using VpnHood.AppLogic.Portal.Dto;

namespace VpnHood.AppLogic.Portal.Authentication;

/// <summary>A sign-in whose first step passed, and that waits for its second factor.</summary>
internal sealed class PortalPendingChallenge
{
    public required PortalSignInChallenge Challenge { get; init; }

    /// <summary>What it was signed in with first, as the session keeps it: a sign-out clears that provider on the device.</summary>
    public required string ProviderId { get; init; }
}
