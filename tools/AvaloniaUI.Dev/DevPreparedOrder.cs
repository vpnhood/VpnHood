using VpnHood.AppLogic.Abstractions.Billing;

namespace VpnHood.App.AvaloniaUI.Dev;

// A purchase's order at the sample account: the sample subscription once the store answers
internal sealed class DevPreparedOrder(DevAccountProvider accountProvider, PurchaseAttribution attribution)
    : IPreparedOrder
{
    public PurchaseAttribution Attribution => attribution;

    public Task CompleteOrder(PurchaseProof purchaseProof, CancellationToken cancellationToken)
    {
        return accountProvider.CompleteOrder(purchaseProof, cancellationToken);
    }
}
