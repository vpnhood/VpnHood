using VpnHood.AppLogic.Api.Billing;
using VpnHood.AppLogic.App.Services.Accounts;
using VpnHood.AppLogic.App.DtoConverters;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Abstractions.UiContexts;

namespace VpnHood.AppLogic.App.ApiImpl;

internal sealed class BillingApi(VpnHoodApp app) : IBillingApi
{
    // NotSupportedException, as the other calls without their backend throw, where it was a bare Exception. Each call
    // awaits, so this failure too comes in its task, where it came before the task to a caller that keeps the task.
    private BillingService BillingService =>
        app.AppServices.AccountService?.BillingService ??
        throw new NotSupportedException("The app has no billing: no account backend, or one with no store.");

    public async Task<IReadOnlyList<SubscriptionPlan>> GetSubscriptionPlans(CancellationToken cancellationToken)
    {
        var storeInfo = await BillingService.GetSubscriptionPlans(cancellationToken).Vhc();
        return storeInfo.SubscriptionPlans.Select(x => x.ToAppDto(storeInfo.UserId)).ToArray();
    }

    // the window this process has, if any: the desktop service never has one, and a store that
    // needs one says so
    public async Task Purchase(PurchaseParams purchaseParams, CancellationToken cancellationToken)
    {
        await BillingService.Purchase(AppUiContext.Context, purchaseParams.ToProvider(), cancellationToken).Vhc();
    }

    public async Task<bool> RestorePurchase(CancellationToken cancellationToken)
    {
        return await BillingService.RestorePurchase(AppUiContext.Context, cancellationToken).Vhc();
    }

    public async Task OpenSubscriptionManagement(CancellationToken cancellationToken)
    {
        await BillingService.OpenSubscriptionManagement(AppUiContext.Context, cancellationToken).Vhc();
    }
}
