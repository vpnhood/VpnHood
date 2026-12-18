using System.Text.Json.Serialization;
using VpnHood.Net.Toolkit.Converters;

namespace VpnHood.Core.Common.Tokens;

/// <summary>
/// Represents what an access key's issuer offers the people of a set of countries, in the apps of a set of stores: free
/// and premium plans, and which locations they may pick.
/// </summary>
/// <remarks>The client and the access manager pick the same one (<see cref="ClientPolicyExtensions.FindFor"/>).</remarks>
public class ClientPolicy
{
    /// <summary>Gets the country codes the policy is for; <c>*</c> stands for any country with no policy of its own.</summary>
    [JsonPropertyName("ccs")]
    public required string[] ClientCountries { get; init; }

    /// <summary>
    /// Gets the stores whose apps the policy is for, by the IDs of the stores they sell through (<c>googleplay</c>,
    /// <c>galaxystore</c>, <c>appstore</c>, <c>microsoft</c>, <c>web</c>), or <see langword="null"/> or none for an
    /// app of any store.
    /// </summary>
    /// <remarks>
    /// An app that sells through a listed store takes this policy before one that lists none for the same country,
    /// and an app with no in-app purchasing takes only one that lists none. An app older than the list takes it for
    /// any store, an older server passes the access manager no store, and nothing checks the store an app states, so
    /// such a policy offers what a policy for any store there would, but for a store's own rules, such as
    /// <see cref="PurchaseUrl"/>.
    /// </remarks>
    // ReSharper disable once StringLiteralTypo
    [JsonPropertyName("sts")]
    public IReadOnlyList<string>? ClientStores { get; init; }

    /// <summary>Gets the country codes of the locations free connections may use, or <see langword="null"/>.</summary>
    [JsonPropertyName("free")]
    public string[]? FreeLocations { get; init; }

    /// <summary>Gets a value indicating whether only the automatic location may be picked.</summary>
    [JsonPropertyName("ao")]
    public bool AutoLocationOnly { get; init; }

    /// <summary>Gets a value indicating whether only locations of unblockable servers are offered.</summary>
    [JsonPropertyName("uo")]
    public bool UnblockableOnly { get; init; }

    /// <summary>
    /// Gets the minutes of a free connection, 0 for no limit, or <see langword="null"/> where none is offered
    /// (<see cref="ConnectPlanId.Normal"/>).
    /// </summary>
    [JsonPropertyName("n")]
    public int? Normal { get; init; }

    /// <summary>
    /// Gets the minutes of a free connection after a rewarded ad, 0 for no limit, or <see langword="null"/> where none
    /// is offered (<see cref="ConnectPlanId.NormalByRewardedAd"/>).
    /// </summary>
    // ReSharper disable once StringLiteralTypo
    [JsonPropertyName("nbr")]
    public int? NormalByRewardedAd { get; init; }

    /// <summary>
    /// Gets the minutes of free time a rewarded ad adds to a free connection made with no ad
    /// (<see cref="ConnectPlanId.Normal"/>), 0 for up to the access's end, or <see langword="null"/> where an ad adds
    /// none. A connection after a rewarded ad gets <see cref="NormalByRewardedAd"/>'s minutes for each ad instead; a
    /// session never changes between free and premium, so an ad never makes a free connection premium.
    /// </summary>
    // ReSharper disable once StringLiteralTypo
    [JsonPropertyName("nebr")]
    public int? NormalExtendByRewardedAd { get; init; }

    /// <summary>
    /// Gets the minutes of a premium trial, 0 for no limit, or <see langword="null"/> where none is offered
    /// (<see cref="ConnectPlanId.PremiumByTrial"/>).
    /// </summary>
    [JsonPropertyName("pbt")]
    public int? PremiumByTrial { get; init; }

    /// <summary>Gets how much premium trial a day allows, or <see langword="null"/> for no daily limit.</summary>
    // ReSharper disable once StringLiteralTypo
    [JsonPropertyName("pbtdl")]
    [JsonConverter(typeof(TimeSpanConverter))]
    public TimeSpan? PremiumByTrialDailyLimit { get; init; }

    /// <summary>
    /// Gets the minutes of premium a rewarded ad gives, 0 for no limit, or <see langword="null"/> where none is offered
    /// (<see cref="ConnectPlanId.PremiumByRewardedAd"/>).
    /// </summary>
    [JsonPropertyName("pbr")]
    public int? PremiumByRewardedAd { get; init; }

    /// <summary>
    /// Gets a value indicating whether a premium session can be extended by a rewarded ad; no client or server acts on
    /// it yet.
    /// </summary>
    [JsonPropertyName("pbe")]
    public bool CanExtendPremiumByAd { get; init; }

    /// <summary>Gets a value indicating whether premium can be bought.</summary>
    [JsonPropertyName("pbp")]
    public bool PremiumByPurchase { get; init; }

    /// <summary>Gets a value indicating whether a premium code can be entered.</summary>
    [JsonPropertyName("pbc")]
    public bool PremiumByCode { get; init; }

    /// <summary>
    /// The shop this operator sells through. Naming one REPLACES the app's own store: the client
    /// shows this page and nothing else, so an in-app store and an outside shop are never offered
    /// side by side. A build shipped through a store shows it only from a policy that lists its store
    /// (<see cref="ClientStores"/>), as a store allows an outside shop in some countries alone.
    /// </summary>
    [JsonPropertyName("pur_url")]
    public Uri? PurchaseUrl { get; init; }
}