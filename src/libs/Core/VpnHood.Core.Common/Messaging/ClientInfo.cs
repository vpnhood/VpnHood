namespace VpnHood.Core.Common.Messaging;

/// <summary>
/// Represents a client as it introduces itself to a server.
/// </summary>
public class ClientInfo
{
    /// <summary>Gets the client's ID, the same for its every session.</summary>
    public required string ClientId { get; init; }

    /// <summary>Gets the client's version.</summary>
    public required string ClientVersion { get; init; }

    /// <summary>Gets the oldest protocol version the client speaks.</summary>
    public int MinProtocolVersion { get; init; }

    /// <summary>Gets the newest protocol version the client speaks.</summary>
    public int MaxProtocolVersion { get; init; }

    /// <summary>Gets the client's user agent, which names its app and platform.</summary>
    public required string UserAgent { get; init; }

    /// <summary>
    /// Gets the ID of the app the client runs in, one for each platform and store, such as
    /// <c>com.vpnhood.connect.android</c>, or <see langword="null"/>.
    /// </summary>
    /// <remarks>The client states it, and nothing checks it: it serves records, never a decision.</remarks>
    public string? AppId { get; init; }

    /// <summary>
    /// Gets the base of the app's IDs, which names the app on every platform and store, such as
    /// <c>com.vpnhood.connect</c>, or <see langword="null"/>.
    /// </summary>
    /// <remarks>The client states it, and nothing checks it: it serves records, never a decision.</remarks>
    public string? AppIdBase { get; init; }

    /// <summary>
    /// Gets the ID of the store the client's app sells through, such as <c>googleplay</c> or <c>web</c>, or
    /// <see langword="null"/> for an app with no in-app purchasing.
    /// </summary>
    /// <remarks>The client states it, and nothing checks it.</remarks>
    public string? BillingStoreId { get; init; }

    /// <summary>Writes the client's ID, as <c>ClientId=...</c>.</summary>
    /// <returns>The text.</returns>
    public override string ToString()
    {
        return $"{nameof(ClientId)}={ClientId}";
    }
}