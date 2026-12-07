using System.Globalization;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Billing;
using VpnHood.AppLogic.Abstractions.UiContexts;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using Windows.Services.Store;

namespace VpnHood.AppLogic.Stores.MicrosoftStore.Billing;

/// <summary>
/// Subscriptions sold through the Microsoft Store: its subscription add-ons, priced and bought with StoreContext.
/// </summary>
/// <remarks>
/// Microsoft hands the app no receipt. The proof is a purchase Store ID key the app makes after the purchase, from the
/// account backend's service ticket and the account's id (<see cref="PurchaseAttribution" />); the backend reads the
/// buyer's subscriptions from Microsoft with it, and the key names the account it was made for. A restore makes the
/// same key for the account restoring, when the Store account holds a live add-on. The Store needs the app's window
/// for every call (<see cref="MicrosoftStoreContext" />), so pricing takes the app's open window.
/// </remarks>
public class MicrosoftStoreBillingProvider : IBillingProvider
{
    // the Store ID key's own limit, once the purchase has gone through: the Store answers it in seconds
    private static readonly TimeSpan ProofTimeout = TimeSpan.FromMinutes(1);

    // the person's time in the Store's purchase dialog, which answers as it closes
    private static readonly TimeSpan PaymentDialogTimeout = TimeSpan.FromMinutes(30);

    // Where a Microsoft account manages its subscriptions: the Store has no in-app surface for it.
    private static readonly Uri SubscriptionManagementUrl = new("https://account.microsoft.com/services");

    /// <inheritdoc/>
    public string ProviderId => StoreIds.Microsoft;

    /// <inheritdoc/>
    public bool IsSubscriptionManagementSupported => true;

    /// <inheritdoc/>
    public PurchaseState PurchaseState { get; private set; }

    /// <inheritdoc/>
    /// <remarks>Opens the Microsoft account's Services and subscriptions page in the browser.</remarks>
    public async Task OpenSubscriptionManagement(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        var launched = await Windows.System.Launcher.LaunchUriAsync(SubscriptionManagementUrl)
            .AsTask(cancellationToken).Vhc();
        if (!launched)
            throw new BillingException(BillingErrorCode.Unavailable, "Windows could not open the subscriptions page.");
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Each product ID is a subscription add-on's Store ID. The Store quotes a price as text; its unformatted
    /// figure is read as a number, and the currency symbol is what the formatted price shows beside it.
    /// </remarks>
    public async Task<IReadOnlyList<SubscriptionPlan>> GetSubscriptionPlans(IReadOnlyList<string> productIds,
        CancellationToken cancellationToken)
    {
        var storeContext = await MicrosoftStoreContext.Create(AppUiContext.RequiredContext, cancellationToken).Vhc();
        var result = await storeContext.GetDurableProducts(productIds, cancellationToken).Vhc();
        if (result.ExtendedError != null)
            throw new BillingException(BillingErrorCode.Unavailable, "The Microsoft Store could not price the subscriptions.",
                result.ExtendedError);

        return result.Products.Values
            .Select(BuildSubscriptionPlan)
            .OfType<SubscriptionPlan>()
            .ToArray();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The plan token is the add-on's Store ID. A purchase the Store account already owns is proven as a new one:
    /// the account backend decides whether it is this account's.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The attribution carries no service ticket.</exception>
    public async Task<PurchaseProof> Purchase(IUiContext? uiContext, PurchaseParams purchaseParams,
        PurchaseAttribution attribution, CancellationToken cancellationToken)
    {
        // the purchase dialog shows over the window
        if (uiContext is null)
            throw new UiContextNotAvailableException();

        var serviceTicket = attribution.ServiceTicket
            ?? throw new InvalidOperationException("The Microsoft Store needs the account backend's service ticket.");

        PurchaseState = PurchaseState.Started;
        try {
            // The caller's cancel ends the purchase before the Store's dialog; once it is up the person may still pay,
            // so its wait is the purchase's own: one a caller left ended with the payment made and no proof
            var storeContext = await MicrosoftStoreContext.Create(uiContext, cancellationToken).Vhc();
            cancellationToken.ThrowIfCancellationRequested();
            StorePurchaseResult result;
            using (var dialogCancellationTokenSource = new CancellationTokenSource(PaymentDialogTimeout)) {
                try {
                    result = await storeContext.RequestPurchase(purchaseParams.PlanToken,
                        dialogCancellationTokenSource.Token).Vhc();
                }
                catch (OperationCanceledException ex) when (dialogCancellationTokenSource.IsCancellationRequested) {
                    throw new TimeoutException("The Microsoft Store's purchase dialog did not answer in 30 minutes.", ex);
                }
            }

            switch (result.Status) {
                case StorePurchaseStatus.Succeeded:
                case StorePurchaseStatus.AlreadyPurchased:
                    break;
                case StorePurchaseStatus.NotPurchased:
                    throw new BillingException(BillingErrorCode.Cancelled, "The purchase was not completed.");
                case StorePurchaseStatus.NetworkError:
                    throw new BillingException(BillingErrorCode.NetworkError,
                        "The Microsoft Store could not be reached.", result.ExtendedError);
                default:
                    throw new BillingException(BillingErrorCode.Unavailable,
                        $"The Microsoft Store refused the purchase. Status: {result.Status}", result.ExtendedError);
            }

            // The key names the buyer, not the purchase: the product says which of their subscriptions it is. On a
            // deadline of its own: the money has moved, and a caller that left now would leave the proof unmade
            using var proofCancellationTokenSource = new CancellationTokenSource(ProofTimeout);
            try {
                return await MakeProof(storeContext, serviceTicket, attribution.UserId, purchaseParams.PlanToken,
                    proofCancellationTokenSource.Token).Vhc();
            }
            catch (OperationCanceledException ex) when (proofCancellationTokenSource.IsCancellationRequested) {
                throw new TimeoutException(
                    "The purchase was made, but the Microsoft Store made no key for it in time. Restore completes it.", ex);
            }
        }
        finally {
            PurchaseState = PurchaseState.None;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Needs the window, as every Store call does. A Store account with a live add-on gets a key for the account
    /// restoring; the account backend finds the subscription with it.
    /// </remarks>
    /// <exception cref="InvalidOperationException">The attribution carries no service ticket.</exception>
    public async Task<PurchaseProof?> RestorePurchase(IUiContext? uiContext, PurchaseAttribution attribution,
        CancellationToken cancellationToken)
    {
        // without the window or the ticket the Store account cannot even be asked: never "nothing to restore"
        if (uiContext is null)
            throw new UiContextNotAvailableException();

        var serviceTicket = attribution.ServiceTicket
            ?? throw new InvalidOperationException("The Microsoft Store needs the account backend's service ticket.");

        var storeContext = await MicrosoftStoreContext.Create(uiContext, cancellationToken).Vhc();
        var license = await storeContext.GetAppLicense(cancellationToken).Vhc();
        if (!license.AddOnLicenses.Values.Any(addOn => addOn.IsActive))
            return null;

        return await MakeProof(storeContext, serviceTicket, attribution.UserId, productId: null, cancellationToken).Vhc();
    }

    /// <inheritdoc/>
    /// <remarks>Nothing to do: the Microsoft Store holds no purchase open for the app to close.</remarks>
    public Task FinishPurchase(PurchaseProof purchaseProof, CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    private static async Task<PurchaseProof> MakeProof(MicrosoftStoreContext storeContext, string serviceTicket,
        string userId, string? productId, CancellationToken cancellationToken)
    {
        var key = await storeContext.GetCustomerPurchaseId(serviceTicket, userId, cancellationToken).Vhc();
        if (string.IsNullOrEmpty(key))
            throw new BillingException(BillingErrorCode.Unavailable,
                "The Microsoft Store made no Store ID key for the purchase.");

        return new PurchaseProof { Value = key, ProductId = productId };
    }

    private static SubscriptionPlan? BuildSubscriptionPlan(StoreProduct product)
    {
        var sku = product.Skus.FirstOrDefault(sku => sku.IsSubscription);
        var basePrice = ParsePrice(product.Price.UnformattedBasePrice);
        var currentPrice = ParsePrice(product.Price.UnformattedPrice);
        if (sku == null || basePrice == null || currentPrice == null) {
            VhLogger.Instance.LogWarning(
                "Could not price a Microsoft Store add-on as a subscription. StoreId: {StoreId}", product.StoreId);
            return null;
        }

        var info = sku.SubscriptionInfo;
        return new SubscriptionPlan {
            BasePrice = basePrice.Value,
            CurrentPrice = currentPrice.Value,
            Period = ToIsoDuration(info.BillingPeriod, info.BillingPeriodUnit),
            TrialPeriod = info.HasTrialPeriod ? ToIsoDuration(info.TrialPeriod, info.TrialPeriodUnit) : null,
            PlanToken = product.StoreId,
            CurrencySymbol = CurrencySymbol(product.Price.FormattedBasePrice),
            CurrencyCode = product.Price.CurrencyCode
        };
    }

    // The Store's unformatted price has no grouping, so its one mark, "7.99" or "7,99", is the decimal one. Read
    // with grouping allowed, "7,99" would be 799.
    private static double? ParsePrice(string? unformatted)
    {
        return double.TryParse(unformatted?.Replace(',', '.'), NumberStyles.AllowDecimalPoint,
            CultureInfo.InvariantCulture, out var price)
            ? price
            : null;
    }

    // What the formatted price shows besides the figure, as "$" in "$7.99" or "€" in "7,99 €".
    private static string CurrencySymbol(string formattedPrice)
    {
        return new string(formattedPrice
            .Where(c => !char.IsDigit(c) && !char.IsWhiteSpace(c) && c is not ('.' or ',' or ' ' or ' '))
            .ToArray());
    }

    private static string ToIsoDuration(uint length, StoreDurationUnit unit)
    {
        return unit switch {
            StoreDurationUnit.Minute => $"PT{length}M",
            StoreDurationUnit.Hour => $"PT{length}H",
            StoreDurationUnit.Day => $"P{length}D",
            StoreDurationUnit.Week => $"P{length}W",
            StoreDurationUnit.Month => $"P{length}M",
            StoreDurationUnit.Year => $"P{length}Y",
            _ => throw new ArgumentOutOfRangeException(nameof(unit), unit, "Unknown Store duration unit.")
        };
    }

    /// <inheritdoc/>
    public void Dispose()
    {
    }
}
