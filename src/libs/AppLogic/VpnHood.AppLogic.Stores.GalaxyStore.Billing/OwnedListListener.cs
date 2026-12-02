using VpnHood.AppLogic.Stores.GalaxyStore.Billing.Iap;

namespace VpnHood.AppLogic.Stores.GalaxyStore.Billing;

// Samsung's answer to one owned-list query: what the store account owns, or the failure
internal class OwnedListListener : Java.Lang.Object, IOnGetOwnedListListener
{
    private readonly TaskCompletionSource<IReadOnlyList<OwnedProductVo>> _taskCompletionSource =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<IReadOnlyList<OwnedProductVo>> Task => _taskCompletionSource.Task;

    public void OnGetOwnedProducts(ErrorVo? errorVo, IList<OwnedProductVo>? ownedProducts)
    {
        if (errorVo != null && errorVo.ErrorCode != HelperDefine.IapErrorNone) {
            _taskCompletionSource.TrySetException(GalaxyStoreBillingErrors.Create(errorVo));
            return;
        }

        _taskCompletionSource.TrySetResult(ownedProducts?.ToArray() ?? []);
    }
}
