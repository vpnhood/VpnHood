namespace VpnHood.AppLogic.Portal.Authentication;

/// <summary>
/// What an app has to keep of a sign-in at an OpenID Connect issuer to go on with its answer (<see cref="OpenIdCodeFlow"/>):
/// where it was, and the sign-in's own secrets.
/// </summary>
internal sealed record OpenIdCodeFlowState
{
    public required string Issuer { get; init; }
    public required string ClientId { get; init; }
    public required string Scope { get; init; }
    public required string CallbackUrl { get; init; }
    public required string Verifier { get; init; }
    public required string State { get; init; }
    public required string Nonce { get; init; }
    public required DateTime StartTime { get; init; }
}
