namespace VpnHood.Core.Common.Tokens;

/// <summary>
/// Provides the choice of a client's policy among an access key's policies.
/// </summary>
public static class ClientPolicyExtensions
{
    /// <summary>Finds the policy for a client's country and the store its app sells through.</summary>
    /// <param name="policies">The access key's policies, or <see langword="null"/>.</param>
    /// <param name="countryCode">The client's country code, or <see langword="null"/> where it has none.</param>
    /// <param name="storeId">The ID of the store the client's app sells through, or <see langword="null"/>.</param>
    /// <returns>
    /// The first policy for the country that lists the store, else the first for the country that lists none, then the
    /// same for <c>*</c>; or <see langword="null"/> where none fits. A policy that lists other stores never fits.
    /// </returns>
    public static ClientPolicy? FindFor(this IReadOnlyList<ClientPolicy>? policies, string? countryCode,
        string? storeId)
    {
        if (policies is null)
            return null;

        return (countryCode != null ? Find(policies, countryCode, storeId, listsStore: true) : null) ??
               (countryCode != null ? Find(policies, countryCode, storeId, listsStore: false) : null) ??
               Find(policies, "*", storeId, listsStore: true) ??
               Find(policies, "*", storeId, listsStore: false);
    }

    private static ClientPolicy? Find(IReadOnlyList<ClientPolicy> policies, string countryCode, string? storeId,
        bool listsStore)
    {
        return policies.FirstOrDefault(x =>
            x.ClientCountries.Contains(countryCode, StringComparer.OrdinalIgnoreCase) &&
            (listsStore
                ? storeId != null && x.ClientStores?.Contains(storeId, StringComparer.OrdinalIgnoreCase) == true
                : x.ClientStores is null || x.ClientStores.Count == 0));
    }
}
