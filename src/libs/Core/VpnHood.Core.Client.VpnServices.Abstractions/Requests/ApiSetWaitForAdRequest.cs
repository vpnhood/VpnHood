namespace VpnHood.Core.Client.VpnServices.Abstractions.Requests;

/// <summary>
/// Represents a request that tells the VPN service the app is about to show the ad the session requires, so the
/// session waits for it; the service answers at once, and the app sends <see cref="ApiSetAdOkRequest"/> or
/// <see cref="ApiAdFailedRequest"/> once the ad is done.
/// </summary>
public class ApiSetWaitForAdRequest : IApiRequest
{
    /// <summary>
    /// Gets the session the ad is for, by its
    /// <see cref="VpnHood.Core.Client.Abstractions.SessionInfo.LocalSessionId"/>, which the service refuses the request
    /// for where it is no longer its session; or <see langword="null"/>, from an older app, for the session of the
    /// moment.
    /// </summary>
    public string? LocalSessionId { get; init; }
}