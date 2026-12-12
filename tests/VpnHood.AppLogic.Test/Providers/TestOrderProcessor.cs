using System.Security.Authentication;
using VpnHood.AppLogic.Abstractions.Billing;

namespace VpnHood.AppLogic.Test.Providers;

// The backend's orders as the contract has them: each made for the person signed in, and refused where nobody is
internal class TestOrderProcessor(TestAuthenticationProvider authenticationProvider) : IOrderProcessor
{
    /// <summary>The backend's grant each order carries, as the Microsoft Store's service ticket.</summary>
    public string? ServiceTicket { get; set; }

    /// <summary>The attribution of the last order prepared.</summary>
    public PurchaseAttribution? LastAttribution { get; private set; }

    public List<PurchaseProof> CompletedOrders { get; } = [];

    /// <summary>
    /// What the backend does once it has verified the order — this is where a store payment
    /// becomes an entitlement. Tests use it to grant the subscription the purchase just paid for.
    /// </summary>
    public Func<PurchaseProof, Task>? OnCompleteOrder { get; set; }

    public Task<IPreparedOrder> PreparePurchase(CancellationToken cancellationToken)
    {
        var userId = authenticationProvider.UserId ??
                     throw new AuthenticationException("Nobody is signed in to prepare the purchase for.");

        var attribution = new PurchaseAttribution { UserId = userId, ServiceTicket = ServiceTicket };
        LastAttribution = attribution;
        return Task.FromResult<IPreparedOrder>(new TestPreparedOrder(this, attribution));
    }

    // an order's completion, as the backend's
    internal async Task CompleteOrder(PurchaseProof purchaseProof, CancellationToken cancellationToken)
    {
        // as the portal's call, which a canceled token ends
        cancellationToken.ThrowIfCancellationRequested();
        CompletedOrders.Add(purchaseProof);
        if (OnCompleteOrder != null)
            await OnCompleteOrder(purchaseProof);
    }
}
