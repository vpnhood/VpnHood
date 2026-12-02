using VpnHood.AppLogic.Stores.GalaxyStore.Billing.Iap;

namespace VpnHood.AppLogic.Stores.GalaxyStore.Billing;

// Samsung's answer to one eligibility query: the pricing each item has for this store account, or the failure
internal class PromotionEligibilityListener : Java.Lang.Object, IOnGetPromotionEligibilityListener
{
    private readonly TaskCompletionSource<IReadOnlyList<PromotionEligibilityVo>> _taskCompletionSource =
        new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<IReadOnlyList<PromotionEligibilityVo>> Task => _taskCompletionSource.Task;

    public void OnGetPromotionEligibility(ErrorVo? errorVo, IList<PromotionEligibilityVo>? eligibilities)
    {
        if (errorVo != null && errorVo.ErrorCode != HelperDefine.IapErrorNone) {
            _taskCompletionSource.TrySetException(GalaxyStoreBillingErrors.Create(errorVo));
            return;
        }

        _taskCompletionSource.TrySetResult(eligibilities?.ToArray() ?? []);
    }
}
