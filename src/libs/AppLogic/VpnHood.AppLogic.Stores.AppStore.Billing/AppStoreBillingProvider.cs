using System.Runtime.Versioning;
using Foundation;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Billing;
using VpnHood.AppLogic.Stores.AppStore.Billing.Exceptions;
using VpnHood.AppLogic.Stores.AppStore.Native;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.Stores.AppStore.Billing;

/// <summary>
/// StoreKit 2 billing. The plan token is the App Store product id (Apple has
/// no base plans — the product IS the plan+cycle); the purchase proof is the
/// SK2 signed transaction (JWS), which the portal's POST /billing/purchases treats as
/// a pointer and re-fetches server-to-server. The bridge mirrors StoreKit as it is, so
/// this app's own rules live here: only subscriptions are sold, an introductory offer
/// shapes the first price, the newest entitlement is the one restored, and a purchase
/// is finished at StoreKit once the portal has redeemed it.
/// </summary>
/// <param name="bridge">The bridge to StoreKit, or <see langword="null"/> for the native one.</param>
public class AppStoreBillingProvider(IStoreKitBridge? bridge = null)
    : IBillingProvider
{
    // the person's time on Apple's payment sheet, which answers as it closes
    private static readonly TimeSpan PaymentSheetTimeout = TimeSpan.FromMinutes(30);

    private readonly IStoreKitBridge _bridge = bridge ?? new NativeStoreKitBridge();

    /// <inheritdoc/>
    public PurchaseState PurchaseState { get; private set; }

    /// <inheritdoc/>
    /// <remarks>It is <see cref="StoreIds.AppStore"/>.</remarks>
    public string ProviderId => StoreIds.AppStore;

    /// <inheritdoc/>
    /// <remarks>
    /// StoreKit shows Apple's own sheet in the app, so the person never leaves it. tvOS has no such sheet, so it is
    /// <see langword="false"/> there: a TV's subscriptions are managed in its Settings or from another of the person's
    /// devices. Nor on a Mac that runs the iPhone or iPad app, where Apple says not to offer it.
    /// </remarks>
    public bool IsSubscriptionManagementSupported =>
        !OperatingSystem.IsTvOS() && !NSProcessInfo.ProcessInfo.IsiOSApplicationOnMac;

    /// <inheritdoc/>
    /// <remarks>StoreKit's manage-subscriptions sheet shows over the window.</remarks>
    /// <returns>A task that completes once the person has closed the sheet.</returns>
    /// <exception cref="BillingException">StoreKit failed to show the sheet, its message attached.</exception>
    [UnsupportedOSPlatform("tvos")]
    public async Task OpenSubscriptionManagement(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        // Apple's sheet shows over the window
        if (uiContext is null)
            throw new UiContextNotAvailableException();

        // as every call of the bridge: its failure is the billing contract's, not StoreKit's own
        await CallBridge(() => _bridge.ShowManageSubscriptions(cancellationToken), cancellationToken).Vhc();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Only subscriptions are priced; an introductory offer the person may still take sets the first price, or the free
    /// trial.
    /// </remarks>
    public async Task<IReadOnlyList<SubscriptionPlan>> GetSubscriptionPlans(IReadOnlyList<string> productIds,
        CancellationToken cancellationToken)
    {
        var products = await CallBridge(() => _bridge.LoadProducts(productIds, cancellationToken), cancellationToken).Vhc();

        // subscriptions are all this app sells; StoreKit gives subscription terms to no other type
        return products
            .Where(product => product.Subscription != null)
            .Select(ToSubscriptionPlan)
            .ToArray();
    }

    // The first price the person actually pays, and any free-trial phase, come from the
    // introductory offer — only while this person may still take it.
    private static SubscriptionPlan ToSubscriptionPlan(StoreKitProduct product)
    {
        var subscription = product.Subscription
                           ?? throw new ArgumentException("The product is not a subscription.", nameof(product));
        var offer = subscription.IsEligibleForIntroOffer ? subscription.IntroductoryOffer : null;
        var trialOffer = offer?.PaymentMode == StoreKitOffer.PaymentModeFreeTrial ? offer : null;
        var paidOffer = trialOffer == null ? offer : null;

        return new SubscriptionPlan {
            PlanToken = product.Id,
            BasePrice = product.Price,
            CurrentPrice = paidOffer?.Price ?? product.Price,
            Period = subscription.PeriodIso,
            TrialPeriod = trialOffer?.PeriodIso,
            CurrencyCode = product.CurrencyCode,
            CurrencySymbol = product.CurrencySymbol
        };
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The plan token is the App Store product ID; the account's ID goes to StoreKit as the purchase's app account token,
    /// which must be a UUID. The proof is StoreKit's signed transaction (JWS). A purchase StoreKit leaves pending, as one
    /// waiting for a parent's approval, throws a <see cref="BillingException"/> with
    /// <see cref="BillingErrorCode.Pending"/>.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The account's ID is not a UUID, or StoreKit answered a purchase without its transaction.
    /// </exception>
    public async Task<PurchaseProof> Purchase(IUiContext? uiContext, PurchaseParams purchaseParams,
        PurchaseAttribution attribution, CancellationToken cancellationToken)
    {
        // the payment sheet shows over the window
        if (uiContext is null)
            throw new UiContextNotAvailableException();

        // Apple binds the purchase to the account via appAccountToken, and accepts only a UUID —
        // the shaping happens here, where that constraint lives. A backend whose account ids are
        // not UUIDs fails with that as the reason, rather than looking like nobody is signed in.
        if (!Guid.TryParse(attribution.UserId, out var appAccountToken))
            throw new InvalidOperationException(
                $"The App Store needs the account id as a UUID. UserId: {attribution.UserId}");

        // The caller's cancel ends the purchase before Apple's sheet; once it is up the person may still pay, so its
        // wait is the purchase's own: one a caller left ended with the payment made and nothing redeemed
        cancellationToken.ThrowIfCancellationRequested();
        PurchaseState = PurchaseState.Started;
        using var sheetCancellationTokenSource = new CancellationTokenSource(PaymentSheetTimeout);
        var sheetToken = sheetCancellationTokenSource.Token;
        try {
            // the sheet's deadline holds whether or not the bridge watches its token
            var purchaseTask = CallBridge(
                () => _bridge.Purchase(purchaseParams.PlanToken, appAccountToken, sheetToken), sheetToken);

            var purchase = await PaymentSheetWait.WaitAsync(purchaseTask, sheetToken).Vhc();
            return purchase.State switch {
                StoreKitPurchase.StatePurchased => ToPurchaseProof(purchase.Transaction
                    ?? throw new InvalidOperationException("StoreKit returned no transaction.")),
                StoreKitPurchase.StateCancelled => throw AppStoreBillingErrors.Cancelled(),
                _ => throw AppStoreBillingErrors.Pending()
            };
        }
        catch (OperationCanceledException ex) when (sheetToken.IsCancellationRequested) {
            throw new TimeoutException("Apple's payment sheet did not answer in 30 minutes.", ex);
        }
        finally {
            PurchaseState = PurchaseState.None;
        }
    }

    /// <inheritdoc/>
    /// <remarks>It presents the newest of the store account's current entitlements, without a new charge.</remarks>
    public async Task<PurchaseProof?> RestorePurchase(IUiContext? uiContext, PurchaseAttribution attribution,
        CancellationToken cancellationToken)
    {
        var entitlements = await CallBridge(() => _bridge.CurrentEntitlements(cancellationToken), cancellationToken).Vhc();

        // one subscription serves an account, so the newest purchase is the one to present
        var newest = entitlements.MaxBy(entitlement => entitlement.PurchaseDate);
        return newest == null ? null : ToPurchaseProof(newest);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// StoreKit keeps a transaction unfinished until the app has delivered it, which here is the portal redeeming its
    /// JWS. A restored transaction may be unfinished too; finishing one already finished changes nothing.
    /// </remarks>
    public async Task FinishPurchase(PurchaseProof purchaseProof, CancellationToken cancellationToken)
    {
        if (purchaseProof is not AppStorePurchaseProof appStoreProof)
            throw new ArgumentException("The proof is not one this provider answered.", nameof(purchaseProof));

        var wasUnfinished = await CallBridge(
            () => _bridge.FinishTransaction(appStoreProof.TransactionId, cancellationToken),
            cancellationToken).Vhc();

        VhLogger.Instance.LogInformation(
            "The App Store transaction is finished. TransactionId: {TransactionId}, WasUnfinished: {WasUnfinished}",
            appStoreProof.TransactionId, wasUnfinished);
    }

    private static AppStorePurchaseProof ToPurchaseProof(StoreKitTransaction transaction)
    {
        return new AppStorePurchaseProof { Value = transaction.Jws, TransactionId = transaction.Id };
    }

    // The billing contract: nothing store-specific crosses the client API. The bridge has no
    // error-code channel (StoreKit failures arrive as plain exceptions with a message), so
    // anything it throws — other than this call's own cancellation — leaves here as a
    // BillingException with code Unknown and the store's message attached.
    private static async Task<T> CallBridge<T>(Func<Task<T>> action, CancellationToken cancellationToken)
    {
        try {
            return await action().Vhc();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch (Exception ex) when (ex is not BillingException) {
            throw AppStoreBillingErrors.Wrap(ex);
        }
    }

    private static async Task CallBridge(Func<Task> action, CancellationToken cancellationToken)
    {
        try {
            await action().Vhc();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch (Exception ex) when (ex is not BillingException) {
            throw AppStoreBillingErrors.Wrap(ex);
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
    }
}
