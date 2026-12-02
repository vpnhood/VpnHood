using VpnHood.AppLogic.Abstractions.Billing;
using VpnHood.AppLogic.Stores.GalaxyStore.Billing.Iap;

namespace VpnHood.AppLogic.Stores.GalaxyStore.Billing;

// Samsung's answer to one payment: its purchase ID as the proof, or the failure
internal class PaymentListener : Java.Lang.Object, IOnPaymentListener
{
    // completed on the Android main thread; whatever awaits the purchase must not resume in that callback
    public TaskCompletionSource<PurchaseProof> TaskCompletionSource { get; } =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<PurchaseProof> Task => TaskCompletionSource.Task;

    public void OnPayment(ErrorVo? errorVo, PurchaseVo? purchaseVo)
    {
        if (errorVo == null) {
            TaskCompletionSource.TrySetException(new BillingException(BillingErrorCode.Unknown,
                "Samsung IAP answered the payment with no result."));
            return;
        }

        if (errorVo.ErrorCode != HelperDefine.IapErrorNone) {
            TaskCompletionSource.TrySetException(GalaxyStoreBillingErrors.Create(errorVo));
            return;
        }

        if (purchaseVo?.PurchaseId == null) {
            TaskCompletionSource.TrySetException(new BillingException(BillingErrorCode.Unknown,
                "Samsung IAP answered the payment with no purchase."));
            return;
        }

        TaskCompletionSource.TrySetResult(new PurchaseProof { Value = purchaseVo.PurchaseId });
    }
}
