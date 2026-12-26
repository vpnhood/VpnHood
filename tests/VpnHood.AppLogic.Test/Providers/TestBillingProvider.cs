using VpnHood.AppLogic.Abstractions.Billing;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;

namespace VpnHood.AppLogic.Test.Providers;

internal class TestBillingProvider : IBillingProvider
{
    public Exception? PurchaseException { get; set; }
    public Exception? SubscriptionPlanException { get; set; }
    public PurchaseProof? RestoreResult { get; set; }
    public PurchaseParams? LastPurchaseParams { get; private set; }
    public PurchaseAttribution? LastAttribution { get; private set; }
    public PurchaseAttribution? LastRestoreAttribution { get; private set; }

    public string ProviderId { get; set; } = StoreIds.GooglePlay;
    public bool IsSubscriptionManagementSupported { get; set; } = true;
    public bool WasSubscriptionManagementOpened { get; private set; }

    public Task OpenSubscriptionManagement(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        WasSubscriptionManagementOpened = true;
        return Task.CompletedTask;
    }

    /// <summary>The product ids the catalog asked to be priced, as the store received them.</summary>
    public IReadOnlyList<string>? LastRequestedProductIds { get; private set; }

    /// <summary>
    /// The store answers without error but prices none of the products, as one whose items are not on sale.
    /// </summary>
    public bool OffersNone { get; set; }

    /// <summary>The currency the plans are priced in, as a store that prices for the person signed in.</summary>
    public string PlanCurrencySymbol { get; set; } = "$";
    public string PlanCurrencyCode { get; set; } = "USD";

    /// <summary>The page each plan is bought on, as the web store's, or null for a purchase in the app.</summary>
    public Uri? PlanCheckoutUrl { get; set; }

    /// <summary>What the store sells beside its month, as a shop's other lengths.</summary>
    public IReadOnlyList<SubscriptionPlan> MorePlans { get; set; } = [];

    public int PricingCount { get; private set; }

    public async Task<IReadOnlyList<SubscriptionPlan>> GetSubscriptionPlans(IReadOnlyList<string> productIds,
        CancellationToken cancellationToken)
    {
        LastRequestedProductIds = productIds;
        PricingCount++;
        cancellationToken.ThrowIfCancellationRequested(); // as a store's call, which a cancel ends
        if (SubscriptionPlanException != null)
            throw SubscriptionPlanException;

        await Task.CompletedTask;
        if (OffersNone)
            return [];

        return [
            new SubscriptionPlan {
                BasePrice = 12,
                CurrentPrice = 9,
                Period = "P1M",
                PlanToken = "test_plan_1m",
                CurrencySymbol = PlanCurrencySymbol,
                CurrencyCode = PlanCurrencyCode,
                CheckoutUrl = PlanCheckoutUrl
            },
            .. MorePlans
        ];
    }

    /// <summary>Runs while the store's sheet would be open — the window a real one leaves the app in.</summary>
    public Func<Task>? WhileStoreIsAnswering { get; set; }

    /// <summary>The store's sheets opened, a purchase each.</summary>
    public int PurchaseCount { get; private set; }

    public async Task<PurchaseProof> Purchase(IUiContext? uiContext, PurchaseParams purchaseParams,
        PurchaseAttribution attribution, CancellationToken cancellationToken)
    {
        PurchaseCount++;
        LastPurchaseParams = purchaseParams;
        LastAttribution = attribution;
        if (PurchaseException != null)
            throw PurchaseException;

        if (WhileStoreIsAnswering != null)
            await WhileStoreIsAnswering().ConfigureAwait(false);

        return new PurchaseProof { Value = "test_purchase_data" };
    }

    /// <summary>
    /// Set to hold each restore until it completes, as a store slow to answer; a cancel ends the wait.
    /// </summary>
    public TaskCompletionSource? RestoreGate { get; set; }
    public TaskCompletionSource RestoreHeld { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public async Task<PurchaseProof?> RestorePurchase(IUiContext? uiContext, PurchaseAttribution attribution,
        CancellationToken cancellationToken)
    {
        LastRestoreAttribution = attribution;
        if (RestoreGate is { } gate) {
            RestoreHeld.TrySetResult();
            await gate.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }

        return RestoreResult;
    }

    /// <summary>The proofs the store was told are delivered, in order.</summary>
    public List<PurchaseProof> FinishedPurchases { get; } = [];
    public Exception? FinishException { get; set; }

    public Task FinishPurchase(PurchaseProof purchaseProof, CancellationToken cancellationToken)
    {
        if (FinishException != null)
            throw FinishException;

        FinishedPurchases.Add(purchaseProof);
        return Task.CompletedTask;
    }

    public PurchaseState PurchaseState => PurchaseState.None;

    /// <summary>Set to make the dispose fail, as a head's provider whose close throws.</summary>
    public Exception? DisposeException { get; init; }

    public int DisposeCount { get; private set; }

    public void Dispose()
    {
        DisposeCount++;
        if (DisposeException != null)
            throw DisposeException;
    }
}
