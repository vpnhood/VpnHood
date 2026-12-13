using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Billing;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Exceptions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.App.Services.Accounts;

// The account provider's store and order processor, which its provider owns and disposes
internal class BillingService(
    AccountService accountService,
    AppBilling billing)
{
    private readonly IBillingProvider _billingProvider = billing.Provider;
    private readonly IOrderProcessor _orderProcessor = billing.OrderProcessor;
    private PurchaseState _purchaseState;

    // One store conversation at a time. Two overlapping ones would each pass the served-check
    // before either finished, open two payment sheets and charge twice — and a provider holding a
    // single completion source (Play's) would hand the second flow's result to the first caller.
    private readonly AsyncLock _storeLock = new();

    public PurchaseState PurchaseState => _purchaseState != PurchaseState.None
        ? _purchaseState
        : _billingProvider.PurchaseState;

    /// <summary>
    /// What this app can sell, priced, with the account it is priced for. Two sides answer it: the account backend
    /// says WHICH products may be sold (a store cannot list an app's own catalog, and a product the backend cannot map
    /// is a payment it cannot turn into access), the store prices and localizes them. A failure is thrown, where the
    /// purchase page's own read (GetStoreInfo) shows it.
    /// </summary>
    public async Task<StoreInfo> GetSubscriptionPlans(CancellationToken cancellationToken)
    {
        var productIds = await accountService.GetProductIds(cancellationToken).Vhc();
        return await GetPricedStoreInfo(productIds, cancellationToken).Vhc();
    }

    public async Task<StoreInfo> GetStoreInfo(CancellationToken cancellationToken)
    {
        try {
            var productIds = await accountService.GetProductIds(cancellationToken).Vhc();
            var storeInfo = await GetPricedStoreInfo(productIds, cancellationToken).Vhc();

            // the backend sells products the store offers none of (not on sale there yet, or not in this region): the
            // person is told the store cannot sell, with a retry, not shown a page without a word on it
            if (productIds.Count > 0 && storeInfo.SubscriptionPlans.Count == 0)
                throw new BillingException(BillingErrorCode.ProductUnavailable,
                    $"The store offers none of the products. ProductIds: {string.Join(", ", productIds)}");

            return storeInfo;
        }
        // the caller's cancel is no store error
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch (Exception ex) {
            return new StoreInfo {
                SubscriptionPlans = [],
                StoreError = ex.ToApiError()
            };
        }
    }

    // A store may price for the person signed in, as the web store does in their currency, so the plans say whom they
    // were asked for: the person signed in as they are asked. A sign-in in that moment can mislabel them, a rare race
    private async Task<StoreInfo> GetPricedStoreInfo(IReadOnlyList<string> productIds,
        CancellationToken cancellationToken)
    {
        var session = await accountService.AuthenticationService.GetSession(cancellationToken).Vhc();
        var subscriptionPlans = await _billingProvider.GetSubscriptionPlans(productIds, cancellationToken).Vhc();
        return new StoreInfo {
            SubscriptionPlans = subscriptionPlans,
            StoreError = null,
            UserId = session?.UserId
        };
    }

    // The redemption's own limit, once the money has moved: the portal's pending retries take seconds
    private static readonly TimeSpan RedeemTimeout = TimeSpan.FromMinutes(2);

    public async Task Purchase(IUiContext? uiContext, PurchaseParams purchaseParams,
        CancellationToken cancellationToken)
    {
        // The buyer is the person signed in as the purchase is asked, named before the store's queue: a silent restore
        // ahead of it takes its time, and a sign-in meanwhile made the purchase the next person's. The run's first ask
        // may sign in by the zero-tap restore, which is done before the buyer is named
        await accountService.AuthenticationService.TryRestoreSession(cancellationToken).Vhc();
        var buyer = accountService.AuthenticationService.UserId;
        using var storeLock = await _storeLock.LockAsync(cancellationToken).Vhc();
        if (accountService.AuthenticationService.UserId != buyer)
            throw new InvalidOperationException(
                "The signed-in account changed while the purchase waited for the store.");

        // Prevention, not refusal (lifecycle §8): the one moment this can be stopped is BEFORE the
        // store's payment sheet — after it the money has moved, and no store refunds on our behalf.
        // Served means served on any channel: a store subscription or the account's chosen code.
        // Inside the lock, so the answer cannot go stale between the asking and the sheet. Of the
        // buyer as the purchase began: a sign-in during the asking would be served by another's answer
        if (await accountService.IsServed(cancellationToken).Vhc())
            throw new AlreadyExistsException("This account is already premium.");

        if (accountService.AuthenticationService.UserId != buyer)
            throw new InvalidOperationException("The signed-in account changed while the purchase was being prepared.");

        try {
            _purchaseState = PurchaseState.Started;
            var order = await _orderProcessor.PreparePurchase(cancellationToken).Vhc();

            // The order is the buyer's, made for the session it captured, and the buyer is still the one signed in: the
            // preparation awaits the backend too, as the Microsoft Store's ticket, and a sign-in meanwhile would open
            // the store's sheet for one account and redeem the payment for another
            if (order.Attribution.UserId != buyer || accountService.AuthenticationService.UserId != buyer)
                throw new InvalidOperationException(
                    "The signed-in account changed while the purchase was being prepared.");

            var purchaseProof = await _billingProvider
                .Purchase(uiContext, purchaseParams, order.Attribution, cancellationToken).Vhc();

            // The money has moved: the redemption is no longer the caller's to cut short, as one that left now left
            // the person charged and not served until a Restore, and Play refunds a purchase nobody acknowledges
            _purchaseState = PurchaseState.Processing;
            using var redeemCancellationTokenSource = new CancellationTokenSource(RedeemTimeout);
            try {
                await CompleteOrder(order, purchaseProof, redeemCancellationTokenSource.Token).Vhc();
            }
            // on its own token, so any cancel there is a limit's, the portal's HTTP limit inside it too
            catch (OperationCanceledException ex) {
                throw new TimeoutException(
                    "The purchase was made, but the account could not take it in time. Restore completes it.", ex);
            }
        }
        finally {
            _purchaseState = PurchaseState.None;
        }
    }

    /// <summary>
    /// Redeems a proof for the account that earned it, the order's buyer — and only that one. A store flow can outlast
    /// the session that started it (the silent restore is fire-and-forget, and a sheet can sit open
    /// while someone signs out and back in), so whoever is signed in when the store finally answers
    /// is not necessarily who began. Redeeming into the wrong account would move paid access to a
    /// stranger; refusing loses nothing, because the proof stays valid and the visible Restore
    /// control presents it again under the right session.
    /// </summary>
    private async Task CompleteOrder(IPreparedOrder order, PurchaseProof purchaseProof,
        CancellationToken cancellationToken)
    {
        if (accountService.AuthenticationService.UserId != order.Attribution.UserId)
            throw new InvalidOperationException(
                "The signed-in account changed while the store was answering; the purchase was not redeemed here.");

        await order.CompleteOrder(purchaseProof, cancellationToken).Vhc();

        // Only a redeemed purchase is closed at the store. A failure to close it is no failure of the
        // purchase - the account has it already, and the store presents it again - so it is logged,
        // never thrown at the person who has just paid.
        try {
            await _billingProvider.FinishPurchase(purchaseProof, cancellationToken).Vhc();
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not finish the purchase at the store. ProviderId: {ProviderId}",
                _billingProvider.ProviderId);
        }

        // The account has the purchase by now: a refresh that fails is no failure of the purchase, and the next one shows
        // it, where it read as a purchase the account could not take
        try {
            await accountService.Refresh(cancellationToken).Vhc();
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "The purchase is redeemed, but the account could not be refreshed yet.");
        }
    }

    /// <summary>
    /// Hands the user to the store's own manage-subscriptions surface. The store does it natively;
    /// no URL reaches the UI, so no UI can open the wrong store or need a browser to exist.
    /// </summary>
    public async Task OpenSubscriptionManagement(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        // The UI decides whether to OFFER this; here is where it is decided whether to DO it. A
        // caller that asks anyway — a stale page, a fork's own UI, a subscription billed by another
        // store — is refused with a reason instead of being handed to a store that opens nothing.
        if (!_billingProvider.IsSubscriptionManagementSupported)
            throw new NotSupportedException("This device cannot show the store's subscription management.");

        // the account as known, as the page that asked showed it: only a subscription this store billed is managed in
        // it, another store's where it was bought, and no subscription has nothing to manage
        var account = await accountService.GetHeldAccount(cancellationToken).Vhc();
        if (account?.Subscription?.StoreId != _billingProvider.ProviderId)
            throw new NotSupportedException("There is no subscription of this store to manage here.");

        await _billingProvider.OpenSubscriptionManagement(uiContext, cancellationToken).Vhc();
    }

    public async Task<bool> RestorePurchase(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        using var storeLock = await _storeLock.LockAsync(cancellationToken).Vhc();

        try {
            _purchaseState = PurchaseState.Started;

            // the order's buyer is the restore's owner, read with the session that redeems it
            var order = await _orderProcessor.PreparePurchase(cancellationToken).Vhc();
            var purchaseProof = await _billingProvider
                .RestorePurchase(uiContext, order.Attribution, cancellationToken).Vhc();

            if (purchaseProof == null)
                return false;

            _purchaseState = PurchaseState.Processing;
            await CompleteOrder(order, purchaseProof, cancellationToken).Vhc();
            return true;
        }
        finally {
            _purchaseState = PurchaseState.None;
        }
    }
}
