namespace VpnHood.AppLogic.Api.Starlink;

/// <summary>Represents what a search for the local relay found (<see cref="IStarlinkApi.FindRouters"/>).</summary>
public sealed class StarlinkFindResult
{
    /// <summary>Gets each router that answered, once, ordered by its name; none where nothing answered.</summary>
    public required IReadOnlyList<MikroTikRouterInfo> Routers { get; init; }

    /// <summary>Gets the profile's relay after the search, with the router it picked where it picks one.</summary>
    public required StarlinkSettings Settings { get; init; }
}
