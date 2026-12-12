using VpnHood.AppLogic.Abstractions.Billing;

namespace VpnHood.AppLogic.Test.Providers;

internal class TestPreparedOrder(TestOrderProcessor orderProcessor, PurchaseAttribution attribution) : IPreparedOrder
{
    public PurchaseAttribution Attribution => attribution;

    public Task CompleteOrder(PurchaseProof purchaseProof, CancellationToken cancellationToken)
    {
        return orderProcessor.CompleteOrder(purchaseProof, cancellationToken);
    }
}
