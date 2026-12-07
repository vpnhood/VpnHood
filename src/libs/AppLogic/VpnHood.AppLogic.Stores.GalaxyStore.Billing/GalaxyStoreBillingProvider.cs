using Android.Content;
using Android.Content.PM;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Billing;
using VpnHood.AppLogic.Stores.GalaxyStore.Billing.Iap;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Client.Devices.Android;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;
using AndroidUri = Android.Net.Uri;
using PurchaseState = VpnHood.AppLogic.Abstractions.Billing.PurchaseState;

namespace VpnHood.AppLogic.Stores.GalaxyStore.Billing;

/// <summary>Provides Galaxy Store's billing, through Samsung In-App Purchase.</summary>
/// <remarks>
/// The account backend verifies and acknowledges each purchase with Samsung's server API, as Samsung recommends for
/// an app with a backend, so the app acknowledges nothing itself.
/// </remarks>
public class GalaxyStoreBillingProvider : IBillingProvider
{
    // the person's time on Samsung's payment window, which answers as it closes
    private static readonly TimeSpan PaymentWindowTimeout = TimeSpan.FromMinutes(30);

    private const string GalaxyStorePackageName = "com.sec.android.app.samsungapps";
    private const string SubscriptionDetailLink = "samsungapps://SubscriptionDetail?purchaseId=";
    private const string StorePageLink = "samsungapps://ProductDetail/";
    private readonly Lazy<IapHelper> _iapHelper;
    private readonly Lock _purchaseLock = new();
    private TaskCompletionSource<PurchaseProof>? _purchaseTask;

    /// <inheritdoc/>
    /// <remarks>
    /// It is the open flow's: Started from the purchase's start until Samsung answers it (or refuses to start it), past
    /// a caller that stopped waiting, as the payment window is still open.
    /// </remarks>
    public PurchaseState PurchaseState =>
        _purchaseTask is { Task.IsCompleted: false } ? PurchaseState.Started : PurchaseState.None;

    /// <inheritdoc/>
    /// <remarks>It is <see cref="StoreIds.GalaxyStore"/>.</remarks>
    public string ProviderId => StoreIds.GalaxyStore;

    /// <summary>Initializes a new instance of the <see cref="GalaxyStoreBillingProvider"/> class.</summary>
    /// <param name="isTestMode">
    /// Whether payments are Samsung's test ones: free, and for the license testers of the seller's profile alone. Samsung
    /// allows it only while the app is Registering or Updating in Seller Portal, so a released build never sets it.
    /// </param>
    public GalaxyStoreBillingProvider(bool isTestMode = false)
    {
        // the app's own context, which every call of the helper outlives; a helper that failed to come is asked for
        // again by the next call (PublicationOnly caches no exception)
        _iapHelper = new Lazy<IapHelper>(() => {
            var iapHelper = IapHelper.GetInstance(Application.Context) ??
                            throw new InvalidOperationException("Samsung IAP gave no helper.");
            var operationMode = isTestMode
                ? HelperDefine.OperationMode.OperationModeTest
                : HelperDefine.OperationMode.OperationModeProduction;
            iapHelper.SetOperationMode(operationMode ??
                                       throw new InvalidOperationException("Samsung IAP has no such operation mode."));
            return iapHelper;
        }, LazyThreadSafetyMode.PublicationOnly);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Galaxy Store's subscription page manages a subscription there: it is <see langword="true"/> where Galaxy Store
    /// is installed and enabled.
    /// </remarks>
    public bool IsSubscriptionManagementSupported => IsGalaxyStoreEnabled();

    /// <inheritdoc/>
    /// <remarks>
    /// It opens Galaxy Store's page of the one subscription the store account owns, by Samsung's deep link, or the
    /// app's page in Galaxy Store where it owns none, several (bought for different accounts, so which one is not
    /// this provider's to pick) or one that cannot be named, or where Galaxy Store opens no such link. It returns once
    /// the link is handed to Android; its query of the subscription does not watch the cancellation token.
    /// </remarks>
    public async Task OpenSubscriptionManagement(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        var appUiContext = (AndroidUiContext)(uiContext ?? throw new UiContextNotAvailableException());
        var appPage = StorePageLink + Application.Context.PackageName;
        var link = await BuildSubscriptionManagementLink(cancellationToken).Vhc() ?? appPage;
        try {
            OpenInGalaxyStore(appUiContext, link);
        }
        catch (ActivityNotFoundException ex) when (link != appPage) {
            VhLogger.Instance.LogWarning(ex, "Galaxy Store opened no subscription page; opening the app's page instead.");
            OpenInGalaxyStore(appUiContext, appPage);
        }
    }

    private static void OpenInGalaxyStore(AndroidUiContext uiContext, string link)
    {
        using var intent = new Intent(Intent.ActionView, AndroidUri.Parse(link));
        intent.SetPackage(GalaxyStorePackageName);
        uiContext.Activity.StartActivity(intent);
    }

    // The subscription's own page names its purchase, which only the store can answer; failing to get it is no
    // reason to refuse, as the app's page in Galaxy Store reaches the person's subscriptions too, one tap further.
    private async Task<string?> BuildSubscriptionManagementLink(CancellationToken cancellationToken)
    {
        try {
            var owned = await GetOwnedSubscriptions(cancellationToken).Vhc();
            // Samsung's whole list, an entry without a purchase ID included: one owned entry is the one to manage
            if (owned is [{ PurchaseId: { Length: > 0 } purchaseId }])
                return SubscriptionDetailLink + Uri.EscapeDataString(purchaseId);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) {
            VhLogger.Instance.LogWarning(ex, "Could not name the owned subscription; opening the app's page instead.");
        }

        return null;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A plan's token is Samsung's item ID. A free trial or a lower first price counts only where Samsung says the
    /// store account may still have it. It does not watch the cancellation token while Samsung answers.
    /// </remarks>
    public async Task<IReadOnlyList<SubscriptionPlan>> GetSubscriptionPlans(IReadOnlyList<string> productIds,
        CancellationToken cancellationToken)
    {
        if (productIds.Count == 0)
            return [];

        try {
            var itemIds = string.Join(",", productIds);
            var products = await GetProducts(itemIds, cancellationToken).Vhc();

            // Samsung lists no item it does not sell yet (an Inactive one): there is nothing to price
            if (products.Count == 0) {
                VhLogger.Instance.LogWarning("Galaxy Store sells none of the products. ProductIds: {ProductIds}", itemIds);
                return [];
            }

            // only the items Samsung sells: one it does not would fail the question for all of them
            var soldIds = string.Join(",", products.Select(x => x.ItemId).OfType<string>().Distinct());
            var eligibilities = await GetPromotionEligibilities(soldIds, cancellationToken).Vhc();
            return products
                .Select(product => BuildSubscriptionPlan(product, eligibilities.GetValueOrDefault(product.ItemId ?? "")))
                .OfType<SubscriptionPlan>()
                .ToArray();
        }
        catch (Exception ex) when (ex is not OperationCanceledException) {
            VhLogger.Instance.LogError(ex, "Could not get the products from Galaxy Store.");
            throw;
        }
    }

    private static SubscriptionPlan? BuildSubscriptionPlan(ProductVo product, string? pricing)
    {
        var period = ToIsoPeriod(product.SubscriptionDurationUnit, product.SubscriptionDurationMultiplier);
        var basePrice = product.ItemPrice?.DoubleValue();
        if (product.ItemId == null || period == null || basePrice is null or <= 0 || product.CurrencyCode == null) {
            VhLogger.Instance.LogWarning("Could not price a Galaxy Store item. ItemId: {ItemId}, Type: {Type}",
                product.ItemId, product.Type);
            return null;
        }

        // Samsung names the price the store account would pay first: its trial, its lower first price or the
        // regular one (TieredPrice, FreeTrial, RegularPrice); without an answer, the regular price is the honest one
        var tieredPrice = pricing == "TieredPrice" && double.TryParse(product.TieredPrice,
            System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture,
            out var price) ? price : (double?)null;

        var trialDays = pricing == "FreeTrial" && int.TryParse(product.FreeTrialPeriod, out var days) && days > 0
            ? days : (int?)null;

        return new SubscriptionPlan {
            PlanToken = product.ItemId,
            BasePrice = basePrice.Value,
            CurrentPrice = tieredPrice ?? basePrice.Value,
            Period = period,
            TrialPeriod = trialDays != null ? $"P{trialDays}D" : null,
            CurrencySymbol = product.CurrencyUnit ?? VhUtils.GetCurrencySymbol(product.CurrencyCode),
            CurrencyCode = product.CurrencyCode
        };
    }

    // Samsung says a subscription's length as a unit and a count ("MONTH", "1"); the plans say it in ISO 8601
    private static string? ToIsoPeriod(string? unit, string? multiplier)
    {
        if (!int.TryParse(multiplier, out var count) || count <= 0)
            return null;

        return unit?.ToUpperInvariant() switch {
            "YEAR" => $"P{count}Y",
            "MONTH" => $"P{count}M",
            "WEEK" => $"P{count}W",
            "DAY" => $"P{count}D",
            _ => null
        };
    }

    private async Task<IReadOnlyList<ProductVo>> GetProducts(string itemIds, CancellationToken cancellationToken)
    {
        var listener = new ProductsDetailsListener();
        _iapHelper.Value.GetProductsDetails(itemIds, listener);
        return await listener.Task.WaitAsync(cancellationToken).Vhc();
    }

    // item id -> Samsung's pricing for this store account; none on a failure, which then prices every plan regularly
    private async Task<IReadOnlyDictionary<string, string>> GetPromotionEligibilities(string itemIds,
        CancellationToken cancellationToken)
    {
        try {
            var listener = new PromotionEligibilityListener();
            if (!_iapHelper.Value.GetPromotionEligibility(itemIds, listener))
                throw new BillingException(BillingErrorCode.Unknown, "Galaxy Store did not take the request.");

            var eligibilities = await listener.Task.WaitAsync(cancellationToken).Vhc();
            return eligibilities
                .Where(x => x.ItemId != null && x.Pricing != null)
                .DistinctBy(x => x.ItemId)
                .ToDictionary(x => x.ItemId ?? "", x => x.Pricing ?? "");
        }
        catch (Exception ex) when (ex is not OperationCanceledException) {
            VhLogger.Instance.LogWarning(ex, "Could not get the promotion eligibility from Galaxy Store.");
            return new Dictionary<string, string>();
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The account's ID goes to Samsung as the obfuscated account ID, which Samsung's server API gives back with the
    /// purchase, and the proof is Samsung's purchase ID. Samsung reports a purchase to the call that started it, and
    /// this provider tracks one at a time: one that finds an unfinished flow throws
    /// <see cref="InvalidOperationException"/>. A token canceled before the call opens no payment window; once the
    /// window is open the person may still pay, so the wait is for Samsung's answer, past the caller's cancel, up to 30
    /// minutes, with a <see cref="TimeoutException"/> past them.
    /// </remarks>
    public async Task<PurchaseProof> Purchase(IUiContext? uiContext, PurchaseParams purchaseParams,
        PurchaseAttribution attribution, CancellationToken cancellationToken)
    {
        // the helper starts its own payment window from the app's context, but a purchase is the person's act and
        // needs a window in front
        _ = (AndroidUiContext)(uiContext ?? throw new UiContextNotAvailableException());

        // Samsung keeps up to 64 bytes of it
        if (System.Text.Encoding.UTF8.GetByteCount(attribution.UserId) > 64)
            throw new InvalidOperationException("The account's ID is longer than Samsung keeps.");

        // a caller that gave up before the sheet opens gets no sheet
        cancellationToken.ThrowIfCancellationRequested();

        // one flow at a time: a second would leave the first caller waiting on a source nothing completes. The app
        // serializes store calls, so this is the fail-loud backstop for a caller that does not; a refused caller
        // leaves the open flow, and so PurchaseState, alone
        var listener = new PaymentListener();
        lock (_purchaseLock) {
            if (_purchaseTask is { Task.IsCompleted: false })
                throw new InvalidOperationException("A purchase is already in progress.");

            _purchaseTask = listener.TaskCompletionSource;
        }

        try {
            if (!StartPayment(purchaseParams.PlanToken, attribution.UserId, listener))
                throw new BillingException(BillingErrorCode.Unknown, "Galaxy Store did not start the payment.");

            // A flow Samsung opened stays the open one until Samsung answers it, even past a caller that gave up: the
            // window is still on screen, and a payment made there, which the caller's cancel left for a Restore, is
            // redeemed now, as Play's
            return await listener.Task.WaitAsync(PaymentWindowTimeout).Vhc();
        }
        catch (Exception ex) when (ex is not OperationCanceledException) {
            VhLogger.Instance.LogError(ex, "Could not complete the Galaxy Store payment.");
            throw;
        }
    }

    // Samsung answers only a flow it started: one it refused, or that failed to start, is let go at once, else every
    // later purchase would find it open
    private bool StartPayment(string itemId, string obfuscatedAccountId, PaymentListener listener)
    {
        var started = false;
        try {
            started = _iapHelper.Value.StartPayment(itemId, obfuscatedAccountId, null, listener);
            return started;
        }
        finally {
            if (!started)
                listener.TaskCompletionSource.TrySetCanceled();
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It asks Samsung for the subscriptions the store account owns, without a prompt, and presents the newest one
    /// bought for the signed-in account, else the newest that names no account (the backend reads its account from
    /// Samsung), and none where each names another account. It does not watch the cancellation token while Samsung
    /// answers.
    /// </remarks>
    public async Task<PurchaseProof?> RestorePurchase(IUiContext? uiContext, PurchaseAttribution attribution,
        CancellationToken cancellationToken)
    {
        // The silent ownership query: it reads what Galaxy Store already knows and never prompts, so it is safe on
        // every sign-in as well as behind the visible Restore control. The backend takes a purchase presented again as
        // a replay, so presenting an owned subscription either recovers it or changes nothing. One store account can
        // own subscriptions bought for two portal accounts: the backend refuses the other's, so it is never sent.
        var owned = (await GetOwnedSubscriptions(cancellationToken).Vhc())
            .Where(x => !string.IsNullOrEmpty(x.PurchaseId))
            .ToArray();
        var pick = owned.FirstOrDefault(x => IsAccount(x.ObfuscatedAccountId, attribution.UserId)) ??
                   owned.FirstOrDefault(x => string.IsNullOrEmpty(x.ObfuscatedAccountId));
        return pick?.PurchaseId == null ? null : new PurchaseProof { Value = pick.PurchaseId };
    }

    // Samsung gives back the obfuscated account ID as the app sent it, or base64-encoded in places
    private static bool IsAccount(string? obfuscatedAccountId, string userId)
    {
        if (string.IsNullOrEmpty(obfuscatedAccountId))
            return false;

        if (string.Equals(obfuscatedAccountId, userId, StringComparison.OrdinalIgnoreCase))
            return true;

        try {
            var decoded = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(obfuscatedAccountId));
            return string.Equals(decoded, userId, StringComparison.OrdinalIgnoreCase);
        }
        catch (FormatException) {
            return false;
        }
    }

    /// <inheritdoc/>
    /// <remarks>It does nothing: the backend acknowledges a Galaxy Store purchase itself, once it has provisioned it.</remarks>
    public Task FinishPurchase(PurchaseProof purchaseProof, CancellationToken cancellationToken)
    {
        return Task.CompletedTask;
    }

    // the subscriptions the store account owns, as Samsung lists them, the newest first
    private async Task<IReadOnlyList<OwnedProductVo>> GetOwnedSubscriptions(CancellationToken cancellationToken)
    {
        var listener = new OwnedListListener();
        if (!_iapHelper.Value.GetOwnedList(HelperDefine.ProductTypeSubscription, listener))
            throw new BillingException(BillingErrorCode.Unknown, "Galaxy Store did not take the request.");

        var owned = await listener.Task.WaitAsync(cancellationToken).Vhc();
        return owned
            .OrderByDescending(x => x.PurchaseDate, StringComparer.Ordinal) // "yyyy-MM-dd HH:mm:ss" sorts as text
            .ToArray();
    }

    // Galaxy Store, which the library's manifest names for package visibility (GalaxyStore.Core), installed and not
    // disabled: a disabled one opens no link
    private static bool IsGalaxyStoreEnabled()
    {
        var packageManager = Application.Context.PackageManager;
        if (packageManager == null)
            return false;

        try {
            return packageManager.GetApplicationInfo(GalaxyStorePackageName, (PackageInfoFlags)0).Enabled;
        }
        catch (PackageManager.NameNotFoundException) {
            return false;
        }
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        GC.SuppressFinalize(this);
    }
}
