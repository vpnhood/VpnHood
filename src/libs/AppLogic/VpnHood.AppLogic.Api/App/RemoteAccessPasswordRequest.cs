namespace VpnHood.AppLogic.Api.App;

/// <summary>
/// Represents a new password for the page of a box with no screen (<see cref="AppDescriptor.IsRemoteAccessKept"/>), as
/// <see cref="IAppApi.SetRemoteAccessPassword"/> takes it.
/// </summary>
public class RemoteAccessPasswordRequest
{
    /// <summary>The fewest characters a password may have: 8.</summary>
    public const int MinPasswordLength = 8;

    /// <summary>The most characters a password may have: 128.</summary>
    public const int MaxPasswordLength = 128;

    /// <summary>
    /// Gets the new password, of <see cref="MinPasswordLength"/> to <see cref="MaxPasswordLength"/> characters.
    /// </summary>
    public required string NewPassword { get; init; }

    /// <summary>
    /// Gets the password set now, which a change asks for, or <see langword="null"/> while none is set
    /// (<see cref="AppState.IsRemoteAccessPasswordSet"/>).
    /// </summary>
    public string? CurrentPassword { get; init; }
}
