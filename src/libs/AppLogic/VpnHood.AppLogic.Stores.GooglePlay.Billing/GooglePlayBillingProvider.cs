using System.Text.Json;
using Android.BillingClient.Api;
using Android.Content;
using Android.Gms.Common;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Billing;
using VpnHood.AppLogic.Stores.GooglePlay.Billing.Exceptions;
using VpnHood.Core.Client.Devices.Android;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;
using PurchaseState = VpnHood.AppLogic.Abstractions.Billing.PurchaseState;
using VpnHood.Core.Client.Devices.Android.Utils;
using VpnHood.AppLogic.Abstractions.UiContexts;

namespace VpnHood.AppLogic.Stores.GooglePlay.Billing;

/// <summary>Provides Google Play's billing, through the Play Billing Library.</summary>
public class GooglePlayBillingProvider : IBillingProvider
{
    private readonly Lazy<BillingClient> _billingClient;

    // the connection under way, which every caller joins: a caller's cancel ends its own wait, never the connection
    private readonly Lock _connectionLock = new();
    private Task<BillingResult>? _connectionTask;
    private readonly Lock _purchaseLock = new();
    private TaskCompletionSource<PurchaseProof>? _purchaseCompletionSource; // the flow Play answers, until its answer
    private bool _isPurchaseAbandoned; // the flow's wait ended at its limit: Play's late answer is redeemed by no one

    // Play answers a connection in a moment; each caller's wait ends here, so one Play never answers holds no caller
    // for good. The connection itself has no cancel, so a later caller joins it again
    private static readonly TimeSpan ConnectionTimeout = TimeSpan.FromSeconds(30);

    // the person's time on Play's payment sheet, which shows only with the app in front, and Play answers as it closes
    private static readonly TimeSpan PaymentSheetTimeout = TimeSpan.FromMinutes(30);

    /// <inheritdoc/>
    public PurchaseState PurchaseState { get; private set; }

    /// <inheritdoc/>
    /// <remarks>It is <see cref="StoreIds.GooglePlay"/>.</remarks>
    public string ProviderId => StoreIds.GooglePlay;

    // Google's documented deep link, and the only mechanism Play offers — the Billing library has no
    // manage-subscriptions call, unlike StoreKit. The account-wide screen is the fallback; the
    // targeted form below opens the app's own subscription directly.
    private const string SubscriptionsUrl = "https://play.google.com/store/account/subscriptions";

    /// <inheritdoc/>
    /// <remarks>
    /// Play's subscriptions screen is its web deep link: it is <see langword="true"/> where the device has an external
    /// browser to open it.
    /// </remarks>
    public bool IsSubscriptionManagementSupported => AndroidBrowserUtils.IsExternalBrowserAvailable();

    /// <inheritdoc/>
    /// <remarks>
    /// It opens Play's subscriptions screen by its deep link: at the app's own subscription where the store account owns
    /// one, and at the account's list otherwise or where that one cannot be named. It returns once the link is handed
    /// to Android. Play's calls take no token: a cancel ends the wait for each, and the wait for its connection ends at
    /// 30 seconds with a <see cref="TimeoutException"/>.
    /// </remarks>
    public async Task OpenSubscriptionManagement(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        var appUiContext = (AndroidUiContext)(uiContext ?? throw new UiContextNotAvailableException());
        var url = await BuildSubscriptionManagementUrl(cancellationToken).Vhc();

        // An implicit view, the way every other outbound link in the app travels: Play holds
        // verified app links for this host and claims it. Naming the package instead would buy
        // determinism at the price of a visibility declaration, and it is not worth that.
        appUiContext.Activity.StartActivity(new Intent(Intent.ActionView, Android.Net.Uri.Parse(url)));
    }

    /// <summary>
    /// The deep link straight to THIS app's subscription when the store owns one, so the user lands
    /// on the thing they asked to manage instead of a list. Naming it needs the owned product id,
    /// which only the store can answer — and failing to get it is not a reason to refuse: the
    /// account-wide screen still manages the subscription, one tap further along.
    /// </summary>
    private async Task<string> BuildSubscriptionManagementUrl(CancellationToken cancellationToken)
    {
        try {
            var packageName = Application.Context.PackageName;
            var productId = (await GetOwnedSubscription(cancellationToken).Vhc())?.Products.FirstOrDefault();
            return productId == null || packageName == null
                ? SubscriptionsUrl
                : $"{SubscriptionsUrl}?sku={Uri.EscapeDataString(productId)}&package={Uri.EscapeDataString(packageName)}";
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex,
                "Could not name the owned subscription; opening the account-wide screen instead.");
            return SubscriptionsUrl;
        }
    }

    /// <summary>Initializes a new instance of the <see cref="GooglePlayBillingProvider"/> class.</summary>
    /// <remarks>It connects to Play's billing service at its first call that needs it.</remarks>
    public GooglePlayBillingProvider()
    {
        _billingClient = new Lazy<BillingClient>(() => {
            var builder = BillingClient.NewBuilder(Application.Context);
            builder.SetListener(PurchasesUpdatedListener);

            // We don't have the On-Time Purchase in this app, but if EnablePendingPurchases is not implemented,
            // we get the error "Pending purchases for one-time products must be supported."
            return builder.EnablePendingPurchases(
                PendingPurchasesParams.NewBuilder().EnableOneTimeProducts().Build()
            ).Build();
        });
    }

    // Play's listener contract: the list is null on every non-Ok result and may be null or empty
    // even with Ok. GoogleBillingErrors.Create refuses an Ok result by design, so the order-less
    // Ok outcomes below are named here explicitly rather than routed through it.
    private void PurchasesUpdatedListener(BillingResult billingResult, IList<Purchase>? purchases)
    {
        TaskCompletionSource<PurchaseProof>? purchaseCompletionSource;
        bool isPurchaseAbandoned;
        lock (_purchaseLock) {
            purchaseCompletionSource = _purchaseCompletionSource;
            isPurchaseAbandoned = _isPurchaseAbandoned;
        }

        if (isPurchaseAbandoned)
            VhLogger.Instance.LogWarning(
                "Google Play answered a purchase the app no longer waited for; a Restore delivers a payment made. " +
                "ResponseCode: {ResponseCode}", billingResult.ResponseCode);

        if (billingResult.ResponseCode != BillingResponseCode.Ok) {
            purchaseCompletionSource?.TrySetException(GoogleBillingErrors.Create(billingResult));
            return;
        }

        var purchasedItem = purchases?.FirstOrDefault();
        if (purchasedItem == null) {
            purchaseCompletionSource?.TrySetException(new BillingException(BillingErrorCode.Unknown,
                "Google Play returned OK without a purchase."));
            return;
        }

        // Play sets no order id while a purchase is still pending; the token alone cannot
        // tell the two apart, so the order id stays the pending probe even though only the
        // token travels onward
        if (purchasedItem.OrderId != null) {
            purchaseCompletionSource?.TrySetResult(new PurchaseProof { Value = purchasedItem.PurchaseToken });
            return;
        }

        // Based on Google document, orderId is null on pending state.
        // The pending state must be handled in the UI to let the user know their subscription will be
        // available when Google accepts payment and changes the purchase state to PURCHASED.
        // Any other order-less purchase is a state Play does not document; it must not throw on us.
        purchaseCompletionSource?.TrySetException(
            purchasedItem.PurchaseState == Android.BillingClient.Api.PurchaseState.Pending
                ? GoogleBillingErrors.Create(billingResult, purchasedItem.PurchaseState)
                : new BillingException(BillingErrorCode.Unknown,
                    $"Google Play returned a purchase without an order id. PurchaseState: {purchasedItem.PurchaseState}"));
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A plan's token names the product and its offer; a device whose Play does not sell subscriptions throws a
    /// <see cref="BillingException"/>. Play's calls take no token: a cancel ends the wait for each, and the wait for its
    /// connection ends at 30 seconds with a <see cref="TimeoutException"/>.
    /// </remarks>
    public async Task<IReadOnlyList<SubscriptionPlan>> GetSubscriptionPlans(IReadOnlyList<string> productIds,
        CancellationToken cancellationToken)
    {
        var billingClient = await GetSafeBillingClient(cancellationToken).Vhc();

        // Check if the purchase subscription is supported on the user's device
        try {
            var isDeviceSupportSubscription =
                billingClient.IsFeatureSupported(BillingClient.FeatureType.Subscriptions);
            if (isDeviceSupportSubscription.ResponseCode == BillingResponseCode.FeatureNotSupported)
                throw GoogleBillingErrors.Create(isDeviceSupportSubscription);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not check supported feature with google play.");
            throw;
        }

        // Get products list from GooglePlay.
        try {
            var products = await GetProducts(billingClient, productIds, cancellationToken).Vhc();

            // One plan per (product, base plan) so every purchasable period surfaces. Which plans exist,
            // their order and labels are catalog decisions and must not be inferred here; the store only prices them.
            var subscriptionPlans = products
                .SelectMany(product => (product.GetSubscriptionOfferDetails() ?? [])
                    .GroupBy(offer => offer.BasePlanId)
                    .Select(basePlanOffers => BuildSubscriptionPlan(product, basePlanOffers)))
                .OfType<SubscriptionPlan>()
                .ToArray();

            return subscriptionPlans;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not get products from google play.");
            throw;
        }
    }

    private static SubscriptionPlan? BuildSubscriptionPlan(ProductDetails product,
        IEnumerable<ProductDetails.SubscriptionOfferDetails> basePlanOffers)
    {
        // GooglePlay only returns offers the user is eligible for; among them pick the one with the
        // lowest paid price. An offer with no paid phase can not be priced and never wins.
        var subscriptionOffer = basePlanOffers
            .OrderBy(offer => offer.PricingPhases.PricingPhaseList
                .Where(pricingPhase => pricingPhase.PriceAmountMicros > 0)
                .Select(pricingPhase => pricingPhase.PriceAmountMicros)
                .DefaultIfEmpty(long.MaxValue)
                .Min())
            .First();

        // phases are ordered by payment sequence: an optional zero-price trial, an optional
        // introductory price, then the recurring base price as the last phase
        var pricingPhases = subscriptionOffer.PricingPhases.PricingPhaseList;
        var basePhase = pricingPhases.LastOrDefault();
        var currentPhase = pricingPhases.FirstOrDefault(pricingPhase => pricingPhase.PriceAmountMicros > 0);
        var trialPhase = pricingPhases.FirstOrDefault(pricingPhase => pricingPhase.PriceAmountMicros == 0);
        if (basePhase == null || currentPhase == null) {
            VhLogger.Instance.LogWarning(
                "Could not price a GooglePlay base plan. ProductId: {ProductId}, BasePlanId: {BasePlanId}",
                product.ProductId, subscriptionOffer.BasePlanId);
            return null;
        }

        var planToken = new SubscriptionPlanToken {
            ProductId = product.ProductId,
            BasePlanId = subscriptionOffer.BasePlanId,
            OfferToken = subscriptionOffer.OfferToken
        };

        return new SubscriptionPlan {
            PlanToken = JsonSerializer.Serialize(planToken),
            BasePrice = basePhase.PriceAmountMicros / 1_000_000.0,
            CurrentPrice = currentPhase.PriceAmountMicros / 1_000_000.0,
            Period = basePhase.BillingPeriod,
            TrialPeriod = trialPhase?.BillingPeriod,
            CurrencySymbol = VhUtils.GetCurrencySymbol(basePhase.PriceCurrencyCode),
            CurrencyCode = basePhase.PriceCurrencyCode
        };
    }

    private static async Task<IReadOnlyList<ProductDetails>> GetProducts(BillingClient billingClient,
        IReadOnlyList<string> productIds, CancellationToken cancellationToken)
    {
        // Create a generic List to hold the product definitions
        var productsToQuery = productIds
            .Select(productId => QueryProductDetailsParams.Product.NewBuilder()
                .SetProductId(productId)
                .SetProductType(BillingClient.ProductType.Subs)
                .Build())
            .ToList();

        // Build the final params object using the list
        var productDetailsParams = QueryProductDetailsParams.NewBuilder()
            .SetProductList(productsToQuery)
            .Build();

        // Query Google Play Billing for Product Details
        // Play's call takes no token: the cancel ends the wait
        var productDetailsResult = await billingClient
            .QueryProductDetailsAsync(productDetailsParams)
            .WaitAsync(cancellationToken)
            .Vhc();

        // Play's own error, where its empty list read as products it does not know
        if (productDetailsResult.Result.ResponseCode != BillingResponseCode.Ok)
            throw GoogleBillingErrors.Create(productDetailsResult.Result);

        // productDetailsResult.ProductDetailsList is obsolete and return null
        return [.. productDetailsResult.ProductDetails];
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The account's ID goes to Play as the obfuscated account ID, and the proof is Play's purchase token. Play reports
    /// every purchase to one listener, so callers must not run two purchases at once; one that finds an unfinished flow
    /// throws <see cref="InvalidOperationException"/>. The sheet opens on the UI thread, never after a cancel. Play's
    /// calls take no token: a cancel ends the wait for each but the sheet's, as the person may still pay, which Play's
    /// answer ends, or 30 minutes with a <see cref="TimeoutException"/>; the wait for its connection ends at 30 seconds
    /// with a <see cref="TimeoutException"/>.
    /// </remarks>
    /// <exception cref="System.Text.Json.JsonException">
    /// The plan token is malformed JSON, or cannot be read as a plan token.
    /// </exception>
    /// <exception cref="InvalidDataException">The plan token holds <c>null</c>.</exception>
    public async Task<PurchaseProof> Purchase(IUiContext? uiContext, PurchaseParams purchaseParams,
        PurchaseAttribution attribution, CancellationToken cancellationToken)
    {
        var appUiContext = (AndroidUiContext)(uiContext ?? throw new UiContextNotAvailableException());
        using var partialActivityScope = AppUiContext.CreatePartialIntentScope();
        var subscriptionToken = JsonUtils.Deserialize<SubscriptionPlanToken>(purchaseParams.PlanToken);

        var billingClient = await GetSafeBillingClient(cancellationToken).Vhc();

        // Get the product details for the selected plan. Only the chosen product is queried: the plan
        // token came from GetSubscriptionPlans, so re-reading the whole catalog here would put a
        // catalog lookup — and its failure modes — inside the purchase flow for nothing.
        var products = await GetProducts(billingClient, [subscriptionToken.ProductId], cancellationToken).Vhc();
        var product = products.SingleOrDefault(x => x.ProductId == subscriptionToken.ProductId)
                      ?? throw new ArgumentException($"Product with id {subscriptionToken.ProductId} not found.");

        // Create the billing flow parameters
        var productParam = BillingFlowParams.ProductDetailsParams.NewBuilder()
            .SetProductDetails(product)
            .SetOfferToken(subscriptionToken.OfferToken)
            .Build();

        // Play takes the account id verbatim as the obfuscated account id
        var billingFlowParams = BillingFlowParams.NewBuilder()
            .SetObfuscatedAccountId(attribution.UserId)
            .SetProductDetailsParamsList([productParam])
            .Build();

        // Play reports every purchase to ONE listener, so this provider tracks one flow at a time: a second would
        // leave the first caller waiting on a source nothing completes. The app serializes store calls, so this is the
        // fail-loud backstop for a caller that does not. Taken under the lock and before any state of the purchase's,
        // so a refused call leaves the other's alone. Completed from Android's main thread by the listener: whatever
        // awaits the purchase must not resume inside that callback frame
        var purchaseCompletionSource =
            new TaskCompletionSource<PurchaseProof>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_purchaseLock) {
            if (_purchaseCompletionSource is { Task.IsCompleted: false })
                throw new InvalidOperationException("A purchase is already in progress.");

            _purchaseCompletionSource = purchaseCompletionSource;
            _isPurchaseAbandoned = false;
        }

        var isLaunched = false;
        try {
            PurchaseState = PurchaseState.Started;

            // On the UI thread, as Play asks; and not once the caller has given up, as Play's sheet would then open
            // with no one waiting for it. Awaited whole: a launch is quick, and a wait cut short might free the flow
            // while the sheet it opened is up, for the next purchase to take its answer
            var activity = appUiContext.Activity;
            var billingResult = await AndroidUtils.RunOnUiThread(activity, () => {
                cancellationToken.ThrowIfCancellationRequested();
                return billingClient.LaunchBillingFlow(activity, billingFlowParams);
            }).Vhc();

            if (billingResult.ResponseCode != BillingResponseCode.Ok)
                throw GoogleBillingErrors.Create(billingResult);

            // Play's sheet is up: only its answer ends the flow, which the caller's cancel no longer cuts short, as the
            // person may still pay, and a proof nobody waited for was never redeemed; so no second flow starts under it
            isLaunched = true;
            try {
                return await purchaseCompletionSource.Task.WaitAsync(PaymentSheetTimeout).Vhc();
            }
            catch (TimeoutException) {
                lock (_purchaseLock)
                    _isPurchaseAbandoned = true;

                throw;
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested) {
            VhLogger.Instance.LogError(ex, "Could not complete the Google Play purchase.");
            throw;
        }
        finally {
            // a flow that never launched frees the next purchase, as no answer of Play's ever ends it
            if (!isLaunched)
                purchaseCompletionSource.TrySetCanceled(CancellationToken.None);

            PurchaseState = PurchaseState.None;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It queries the store account's subscriptions, without a prompt, and presents the newest one Play has given an
    /// order ID, so not one still pending. Play's calls take no token: a cancel ends the wait for each, and the wait for
    /// its connection ends at 30 seconds with a <see cref="TimeoutException"/>.
    /// </remarks>
    public async Task<PurchaseProof?> RestorePurchase(IUiContext? uiContext, PurchaseAttribution attribution,
        CancellationToken cancellationToken)
    {
        // The SILENT ownership query (lifecycle §7): reads what the device already knows and never
        // prompts, so it is safe on every sign-in as well as behind the visible Restore control.
        // Renewals still arrive via real-time developer notifications; what only this query can do
        // is hand an owned subscription to a BRAND-NEW account — the way back after a deletion.
        // The backend treats a re-presented purchase as an idempotent replay, so returning the
        // newest owned subscription either recovers it or changes nothing.
        var purchase = await GetOwnedSubscription(cancellationToken).Vhc();
        return purchase == null ? null : new PurchaseProof { Value = purchase.PurchaseToken };
    }

    /// <inheritdoc/>
    /// <remarks>It does nothing: the backend acknowledges a Play purchase itself, once it has provisioned it.</remarks>
    public Task FinishPurchase(PurchaseProof purchaseProof, CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    /// <summary>The newest subscription this store account already owns, or null when it owns none.</summary>
    private async Task<Purchase?> GetOwnedSubscription(CancellationToken cancellationToken)
    {
        var billingClient = await GetSafeBillingClient(cancellationToken).Vhc();
        var queryPurchasesParams = QueryPurchasesParams.NewBuilder()
            .SetProductType(BillingClient.ProductType.Subs)
            .Build();

        var queryResult = await billingClient.QueryPurchasesAsync(queryPurchasesParams).WaitAsync(cancellationToken)
            .Vhc();
        if (queryResult.Result.ResponseCode != BillingResponseCode.Ok)
            throw GoogleBillingErrors.Create(queryResult.Result);

        return queryResult.Purchases
            .Where(x => x.OrderId != null) // Play sets no order id while a purchase is still pending
            .OrderByDescending(x => x.PurchaseTime)
            .FirstOrDefault();
    }

    // Play's connection takes no token: a cancel or ConnectionTimeout ends the wait, and the connection goes on for the
    // next caller to join
    private async Task<BillingClient> GetSafeBillingClient(CancellationToken cancellationToken)
    {
        // a caller canceled already makes no client and starts no connection
        cancellationToken.ThrowIfCancellationRequested();
        if (_billingClient.Value.IsReady)
            return _billingClient.Value;

        try {
            var googleApiAvailability = GoogleApiAvailability.Instance;
            var result = googleApiAvailability.IsGooglePlayServicesAvailable(Application.Context);
            if (result != ConnectionResult.Success)
                throw GoogleBillingErrors.PlayUnavailable();

            Task<BillingResult> connectionTask;
            lock (_connectionLock) {
                // a connection made since the look above
                if (_billingClient.Value.IsReady)
                    return _billingClient.Value;

                if (_connectionTask is null or { IsCompleted: true })
                    _connectionTask = _billingClient.Value.StartConnectionAsync();

                connectionTask = _connectionTask;
            }

            var billingResult = await connectionTask.WaitAsync(ConnectionTimeout, cancellationToken).Vhc();
            if (billingResult.ResponseCode != BillingResponseCode.Ok)
                throw GoogleBillingErrors.Create(billingResult);

            return _billingClient.Value;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not start connection to google play.");
            throw;
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        if (_billingClient.IsValueCreated)
            _billingClient.Value.Dispose();
    }
}