namespace VpnHood.AppLogic.Abstractions.Billing;

/// <summary>
/// Represents one purchase's order at the account backend, made for the account signed in when it was prepared
/// (<see cref="IOrderProcessor.PreparePurchase" />): it tells the store whose account pays, and redeems the store's
/// proof for that account alone.
/// </summary>
public interface IPreparedOrder
{
    /// <summary>
    /// Gets what the store must be told before it takes the payment, so the order comes back to its buyer.
    /// </summary>
    PurchaseAttribution Attribution { get; }

    /// <summary>
    /// Hands the store's proof of purchase to the backend, for the order's buyer, and waits until it is turned into
    /// access.
    /// </summary>
    /// <param name="purchaseProof">The store's proof of purchase.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that completes once the purchase is turned into access.</returns>
    /// <remarks>
    /// It acts by the buyer's session as it stands at each try, a new session of the same person included, and never by
    /// another person's: where the buyer is no longer the one signed in, it leaves the purchase unredeemed for the
    /// buyer's Restore.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The account signed in is no longer the order's buyer, or the store had not settled the payment by the backend's
    /// last try; a later Restore may succeed.
    /// </exception>
    /// <exception cref="VpnHood.Net.Toolkit.ApiClients.ApiException">
    /// The account backend refused the request.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    Task CompleteOrder(PurchaseProof purchaseProof, CancellationToken cancellationToken);
}
