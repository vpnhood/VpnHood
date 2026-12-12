using VpnHood.AppLogic.Abstractions.Accounts;

namespace VpnHood.AppLogic.Abstractions.Billing;

/// <summary>
/// The in-app purchase capability of an account provider. Purchasing always needs both sides:
/// the store that collects the payment and the backend that reconciles the order and delivers
/// access. Which products the store is asked to price is the backend's answer too —
/// <see cref="IAccountProvider.GetProductIds" />.
/// </summary>
public sealed class AppBilling
{
    /// <summary>The store: prices the products, collects the payment.</summary>
    public required IBillingProvider Provider { get; init; }

    /// <summary>
    /// The backend: makes each purchase's order, which turns the completed purchase into delivered access.
    /// </summary>
    public required IOrderProcessor OrderProcessor { get; init; }
}
