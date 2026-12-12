namespace VpnHood.AppLogic.Abstractions.Billing;

/// <summary>
/// Backend-specific purchase reconciliation. The billing provider talks to the platform store;
/// the order processor talks to the account backend before and after the store purchase.
/// </summary>
public interface IOrderProcessor
{
    /// <summary>
    /// Called before the store's payment flow opens, and before a restore: makes the order for the account signed in
    /// now, which says what the purchase must be attributed to and redeems the store's proof for that account alone. It
    /// is the point where a backend could also reserve an order of its own.
    /// </summary>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task whose result is the order.</returns>
    /// <exception cref="System.Security.Authentication.AuthenticationException">Nobody is signed in.</exception>
    /// <exception cref="VpnHood.Net.Toolkit.ApiClients.ApiException">
    /// The account backend refused a grant the store needs, as the Microsoft Store's service ticket.
    /// </exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    Task<IPreparedOrder> PreparePurchase(CancellationToken cancellationToken);
}
