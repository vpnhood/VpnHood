using Android.BillingClient.Api;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Billing;
using VpnHood.AppLogic.Stores.GooglePlay.Billing.Exceptions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.Stores.GooglePlay.Billing;

// The one purchase flow Play answers, and the client it was launched on (PurchaseFlowSlot), with Play's answers read:
// an answer settles the flow only where it comes from that client, never a retired client's late one
internal sealed class PlayPurchaseFlow
{
    private readonly PurchaseFlowSlot<BillingClient, PurchaseProof> _slot = new();

    public TaskCompletionSource<PurchaseProof> Begin(BillingClient client)
    {
        return _slot.Begin(client);
    }

    public void Abandon(TaskCompletionSource<PurchaseProof> completionSource)
    {
        _slot.Abandon(completionSource);
    }

    // Play's listener contract: the list is null on every non-Ok result and may be null or empty
    // even with Ok. GoogleBillingErrors.Create refuses an Ok result by design, so the order-less
    // Ok outcomes below are named here explicitly rather than routed through it.
    public void Settle(BillingClient? client, BillingResult billingResult, IList<Purchase>? purchases)
    {
        var completionSource = _slot.Find(client);
        if (completionSource == null) {
            VhLogger.Instance.LogWarning(
                "Google Play answered a purchase no flow of its client waits on, as one abandoned at its limit; a " +
                "Restore delivers a payment made. ResponseCode: {ResponseCode}", billingResult.ResponseCode);

            return;
        }

        if (billingResult.ResponseCode != BillingResponseCode.Ok) {
            completionSource.TrySetException(GoogleBillingErrors.Create(billingResult));
            return;
        }

        var purchasedItem = purchases?.FirstOrDefault();
        if (purchasedItem == null) {
            completionSource.TrySetException(new BillingException(BillingErrorCode.Unknown,
                "Google Play returned OK without a purchase."));

            return;
        }

        // Play sets no order id while a purchase is still pending; the token alone cannot
        // tell the two apart, so the order id stays the pending probe even though only the
        // token travels onward
        if (purchasedItem.OrderId != null) {
            completionSource.TrySetResult(new PurchaseProof { Value = purchasedItem.PurchaseToken });
            return;
        }

        // Based on Google document, orderId is null on pending state.
        // The pending state must be handled in the UI to let the user know their subscription will be
        // available when Google accepts payment and changes the purchase state to PURCHASED.
        // Any other order-less purchase is a state Play does not document; it must not throw on us.
        completionSource.TrySetException(
            purchasedItem.PurchaseState == Android.BillingClient.Api.PurchaseState.Pending
                ? GoogleBillingErrors.Create(billingResult, purchasedItem.PurchaseState)
                : new BillingException(BillingErrorCode.Unknown,
                    "Google Play returned a purchase without an order id. " +
                    $"PurchaseState: {purchasedItem.PurchaseState}"));
    }
}
