using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Net.Toolkit.Extensions;
using Windows.Services.Store;
using WinRT.Interop;
using VpnHood.AppLogic.Abstractions.UiContexts;

namespace VpnHood.AppLogic.Stores.MicrosoftStore;

/// <summary>
/// The Microsoft Store's context for the person, which the updates, the reviews and the subscriptions
/// (VpnHood.AppLogic.Stores.MicrosoftStore.Billing) share: its dialogs are owned by the app's window, and its calls run
/// on the window's thread.
/// </summary>
/// <remarks>
/// A desktop app's StoreContext with no owner window answers wrongly or fails (Microsoft Learn, "Using the
/// StoreContext class with the Desktop Bridge"), and a call off the UI thread fails with 0x80070578 - the reference
/// asks the UI thread of every call that opens a dialog, and names the error for the update query too. A call that
/// never runs, its window gone, ends with the caller's token.
/// </remarks>
public sealed class MicrosoftStoreContext
{
    // the person's time in the Store's purchase dialog, which answers as it closes
    private static readonly TimeSpan PurchaseDialogTimeout = TimeSpan.FromMinutes(30);

    private readonly IWindowHandleUiContext _uiContext;
    private readonly StoreContext _storeContext;

    private MicrosoftStoreContext(IWindowHandleUiContext uiContext, StoreContext storeContext)
    {
        _uiContext = uiContext;
        _storeContext = storeContext;
    }

    /// <summary>Creates the context for the app's window.</summary>
    /// <param name="uiContext">The app's UI context, which must give its window's handle.</param>
    /// <param name="cancellationToken">Ends the wait for the window's handle.</param>
    /// <returns>The context, its dialogs owned by that window.</returns>
    /// <exception cref="NotSupportedException">The UI context has no window.</exception>
    public static async Task<MicrosoftStoreContext> Create(IUiContext uiContext, CancellationToken cancellationToken)
    {
        var windowUiContext = uiContext as IWindowHandleUiContext ??
                              throw new NotSupportedException("The Microsoft Store needs a window to own its dialogs.");
        var windowHandle = await windowUiContext.GetWindowHandle().WaitAsync(cancellationToken).Vhc();
        var storeContext = StoreContext.GetDefault();
        InitializeWithWindow.Initialize(storeContext, windowHandle);
        return new MicrosoftStoreContext(windowUiContext, storeContext);
    }

    // On the window's thread, where the Store's calls must run; and not once the caller has given up, as a dialog would
    // then open with no one waiting for it. A call that never runs, its window gone, ends with the caller's token
    private async Task<T> RunOnUiThread<T>(Func<Task<T>> startOperation, CancellationToken cancellationToken)
    {
        var operationTask = await _uiContext.RunOnUiThread(() => cancellationToken.IsCancellationRequested
                ? Task.FromCanceled<T>(cancellationToken)
                : startOperation())
            .WaitAsync(cancellationToken).Vhc();

        return await operationTask.Vhc();
    }

    /// <summary>Gets the Store's updates for the app and its optional packages.</summary>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>The updates, none when the app is current.</returns>
    public async Task<IReadOnlyList<StorePackageUpdate>> GetUpdates(CancellationToken cancellationToken)
    {
        var updates = await RunOnUiThread(
            () => _storeContext.GetAppAndOptionalStorePackageUpdatesAsync().AsTask(cancellationToken),
            cancellationToken).Vhc();

        return updates.ToArray();
    }

    /// <summary>Asks the Store to download and install the updates, with its own dialog.</summary>
    /// <param name="updates">The updates, from <see cref="GetUpdates" />.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>The Store's result.</returns>
    public async Task<StorePackageUpdateResult> RequestDownloadAndInstall(IReadOnlyList<StorePackageUpdate> updates,
        CancellationToken cancellationToken)
    {
        return await RunOnUiThread(
            () => _storeContext.RequestDownloadAndInstallStorePackageUpdatesAsync(updates).AsTask(cancellationToken),
            cancellationToken).Vhc();
    }

    /// <summary>Opens the Store's rate-and-review dialog for the app.</summary>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>The Store's result.</returns>
    public async Task<StoreRateAndReviewResult> RequestRateAndReview(CancellationToken cancellationToken)
    {
        return await RunOnUiThread(
            () => _storeContext.RequestRateAndReviewAppAsync().AsTask(cancellationToken),
            cancellationToken).Vhc();
    }

    /// <summary>Gets the app's Durable add-ons with the given Store IDs, priced for the person.</summary>
    /// <param name="storeIds">The add-ons' Store IDs.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>The Store's answer.</returns>
    /// <remarks>
    /// A subscription add-on is a Durable product whose SKU is a subscription: the Store has no product kind of its own
    /// for it.
    /// </remarks>
    public async Task<StoreProductQueryResult> GetDurableProducts(IReadOnlyList<string> storeIds,
        CancellationToken cancellationToken)
    {
        return await RunOnUiThread(
            () => _storeContext.GetStoreProductsAsync(["Durable"], storeIds).AsTask(cancellationToken),
            cancellationToken).Vhc();
    }

    /// <summary>Opens the Store's purchase dialog for an add-on.</summary>
    /// <param name="storeId">The add-on's Store ID.</param>
    /// <param name="cancellationToken">
    /// Ends the purchase while its dialog waits for the window's thread, and the dialog then never opens; once it is
    /// open the person may pay, so only its answer, or 30 minutes, ends the wait.
    /// </param>
    /// <returns>The Store's result.</returns>
    /// <exception cref="TimeoutException">The dialog did not answer in 30 minutes.</exception>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled before the dialog opened.
    /// </exception>
    public async Task<StorePurchaseResult> RequestPurchase(string storeId, CancellationToken cancellationToken)
    {
        using var dialogCancellationTokenSource = new CancellationTokenSource(PurchaseDialogTimeout);
        var dialogToken = dialogCancellationTokenSource.Token;
        var dialog = new QueuedStoreDialog<StorePurchaseResult>(cancellationToken, dialogToken);
        var queueTask = _uiContext.RunOnUiThread(() => dialog.TryLaunch(
            () => _storeContext.RequestPurchaseAsync(storeId).AsTask(dialogToken)));

        try {
            return await dialog.Wait(queueTask).Vhc();
        }
        catch (OperationCanceledException ex) when (dialogToken.IsCancellationRequested) {
            throw new TimeoutException("The Microsoft Store's purchase dialog did not answer in 30 minutes.", ex);
        }
    }

    /// <summary>Gets the app's license, with the add-ons the person holds.</summary>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>The license.</returns>
    public async Task<StoreAppLicense> GetAppLicense(CancellationToken cancellationToken)
    {
        return await RunOnUiThread(
            () => _storeContext.GetAppLicenseAsync().AsTask(cancellationToken),
            cancellationToken).Vhc();
    }

    /// <summary>
    /// Gets the purchase Store ID key: the person's proof for the account backend, made from its service ticket and the
    /// account's id.
    /// </summary>
    /// <param name="serviceTicket">The account backend's service ticket.</param>
    /// <param name="publisherUserId">The account's id, which the key names.</param>
    /// <param name="cancellationToken">Ends the wait.</param>
    /// <returns>The key; an empty one is the Store's refusal.</returns>
    public async Task<string> GetCustomerPurchaseId(string serviceTicket, string publisherUserId,
        CancellationToken cancellationToken)
    {
        return await RunOnUiThread(
            () => _storeContext.GetCustomerPurchaseIdAsync(serviceTicket, publisherUserId).AsTask(cancellationToken),
            cancellationToken).Vhc();
    }
}
