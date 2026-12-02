using VpnHood.AppLogic.Stores.GalaxyStore.Billing.Iap;

namespace VpnHood.AppLogic.Stores.GalaxyStore.Billing;

// Samsung's answer to one products query: the items it knows, or the failure
internal class ProductsDetailsListener : Java.Lang.Object, IOnGetProductsDetailsListener
{
    private readonly TaskCompletionSource<IReadOnlyList<ProductVo>> _taskCompletionSource =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<IReadOnlyList<ProductVo>> Task => _taskCompletionSource.Task;

    public void OnGetProducts(ErrorVo? errorVo, IList<ProductVo>? products)
    {
        if (errorVo != null && errorVo.ErrorCode != HelperDefine.IapErrorNone) {
            _taskCompletionSource.TrySetException(GalaxyStoreBillingErrors.Create(errorVo));
            return;
        }

        _taskCompletionSource.TrySetResult(products?.ToArray() ?? []);
    }
}
