using System.Diagnostics.CodeAnalysis;
using System.Text.Json.Serialization;
using Android.Content;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Updaters;
using VpnHood.Core.Client.Devices.Android;
using VpnHood.Core.Client.Devices.Android.Utils;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;
using AndroidUri = Android.Net.Uri;

namespace VpnHood.AppLogic.Stores.GalaxyStore;

/// <summary>
/// Provides Galaxy Store's update: Samsung documents no update API for an app, and its distribution guide allows no
/// update from outside the store (1.1.8), so the check reads the version Galaxy Store has for sale, from the data of the
/// store's own app page, and the update opens the app's Galaxy Store page, where the person updates or declines.
/// </summary>
/// <remarks>
/// The page's data is the Galaxy Store website's, which Samsung does not document: where it fails or changes, the check
/// throws. It finds no version for an app not for sale, which the store answers with its code for a content it has not
/// registered (9900). The page lists one version for every device: the one each can take while the app has one binary
/// in Galaxy Store and its updates go to everyone at once.
/// </remarks>
/// <param name="appVersion">The installed app's version, which the store's is compared with.</param>
/// <param name="packageName">The app's package name, by which Galaxy Store knows it.</param>
public class GalaxyStoreAppUpdaterProvider(Version appVersion, string packageName) : IAppUpdaterProvider
{
    private const string GalaxyStorePackageName = "com.sec.android.app.samsungapps";
    private const string StoreDetailUrl = "https://galaxystore.samsung.com/api/detail/";
    private const string NotRegisteredErrCode = "9900";
    private const string StorePageLink = "samsungapps://ProductDetail/";
    private const string StoreWebPageUrl = "https://galaxystore.samsung.com/detail/";

    // a DNS lookup can take minutes, and on Android the HttpClient's own timeout cannot end it
    private static readonly TimeSpan StoreTimeout = TimeSpan.FromSeconds(30);
    private AppUpdateState _state = AppUpdateState.None;

    /// <inheritdoc/>
    /// <remarks>It is <see langword="true"/>: Galaxy Store's page shows the update.</remarks>
    public bool HasOwnScreen => true;

    /// <inheritdoc/>
    /// <remarks>It is <see langword="true"/>: a read of Galaxy Store's page data that fails throws.</remarks>
    public bool IsNoneAnswer => true;

    /// <inheritdoc/>
    /// <remarks>It is <see langword="false"/>: Galaxy Store installs the update, and stops the app itself.</remarks>
    public bool IsInstalling => false;

    /// <inheritdoc/>
    /// <remarks>
    /// It reads the version Galaxy Store has for sale, and compares it with the installed one by their major, minor and
    /// build numbers.
    /// </remarks>
    public async Task<AppUpdateState> Check(AppRelease? feedRelease, IUiContext? uiContext,
        CancellationToken cancellationToken)
    {
        VhLogger.Instance.LogDebug("Checking for Galaxy Store update availability...");
        var storeVersion = await FetchStoreVersion(cancellationToken).Vhc();
        if (storeVersion is null) {
            VhLogger.Instance.LogDebug("Galaxy Store update is not available. The store has no version of the app.");
            _state = AppUpdateState.None;
            return _state;
        }

        VhLogger.Instance.LogDebug("Galaxy Store version: {StoreVersion}, Current version: {CurrentVersion}",
            storeVersion, appVersion);
        _state = Normalize(storeVersion) > Normalize(appVersion)
            ? new AppUpdateState { Stage = AppUpdateStage.Available }
            : AppUpdateState.None;
        return _state;
    }

    /// <inheritdoc/>
    /// <remarks>It gives the last check's state.</remarks>
    public AppUpdateState GetState(AppRelease? feedRelease)
    {
        return _state;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It opens the app's page in Galaxy Store, or on the Galaxy Store website where the store app is missing, and
    /// completes once the page is open.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Neither Galaxy Store nor a browser could open the page.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public Task StartUpdate(AppRelease? feedRelease, IUiContext? uiContext,
        CancellationToken cancellationToken)
    {
        var activity = ((AndroidUiContext)(uiContext ?? throw new UiContextNotAvailableException())).Activity;
        cancellationToken.ThrowIfCancellationRequested();
        VhLogger.Instance.LogDebug("Opening the Galaxy Store page for update...");

        // a canceled update opens nothing, even once queued for the UI thread; the store's own link goes to Galaxy
        // Store alone, so no other app that claims its scheme takes it, and the website's to the person's browser
        return AndroidUtils.RunOnUiThread(activity, () => {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryOpen(activity, StorePageLink + packageName, GalaxyStorePackageName) &&
                !TryOpen(activity, StoreWebPageUrl + packageName, targetPackage: null))
                throw new InvalidOperationException("Could not open the Galaxy Store page.");
        });
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It always throws <see cref="NotSupportedException"/>: Galaxy Store installs on its own page.
    /// </remarks>
    public Task CompleteUpdate(AppRelease? feedRelease, IUiContext? uiContext,
        CancellationToken cancellationToken)
    {
        throw new NotSupportedException("Galaxy Store installs its update on its own page.");
    }

    /// <inheritdoc/>
    /// <remarks>It gives <see langword="false"/>: the update runs in the Galaxy Store app.</remarks>
    public Task<bool> ResumeUpdate(IUiContext uiContext, CancellationToken cancellationToken)
    {
        return Task.FromResult(false);
    }

    /// <inheritdoc/>
    /// <remarks>It is <see langword="false"/>: Galaxy Store keeps its own automatic update setting.</remarks>
    public bool IsAutomaticUpdateSupported => false;

    /// <inheritdoc/>
    /// <remarks>It always throws <see cref="NotSupportedException"/>.</remarks>
    public Task<bool> IsAutomaticUpdateOn(CancellationToken cancellationToken)
    {
        throw new NotSupportedException("Galaxy Store keeps its own automatic update setting.");
    }

    /// <inheritdoc/>
    /// <remarks>It always throws <see cref="NotSupportedException"/>.</remarks>
    public Task SetAutomaticUpdate(bool isOn, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("Galaxy Store keeps its own automatic update setting.");
    }

    // whether the page opened: a missing app or one Android does not let this app start fails it, and the next way
    // is tried
    private static bool TryOpen(Activity activity, string link, string? targetPackage)
    {
        try {
            using var intent = new Intent(Intent.ActionView, AndroidUri.Parse(link));
            if (targetPackage != null)
                intent.SetPackage(targetPackage);

            activity.StartActivity(intent);
            return true;
        }
        catch (Exception ex) when (ex is ActivityNotFoundException or Java.Lang.SecurityException) {
            VhLogger.Instance.LogDebug(ex, "Could not open the Galaxy Store page. Link: {Link}", link);
            return false;
        }
    }

    private static Version Normalize(Version version) =>
        new(version.Major, version.Minor, Math.Max(version.Build, 0));

    // the version Galaxy Store has for sale, as "9.2.881" or "9.2.881 build 3"; none for an app the store has not
    // registered (9900), and any other answer is one the check does not know, as after the site has changed
    private async Task<Version?> FetchStoreVersion(CancellationToken cancellationToken)
    {
        // ReSharper disable once ShortLivedHttpClient
        using var httpClient = new HttpClient();
        var detailJson = await httpClient
            .GetStringAsync(StoreDetailUrl + Uri.EscapeDataString(packageName), cancellationToken)
            .WaitAsync(StoreTimeout, cancellationToken).Vhc();

        var detail = JsonUtils.Deserialize<StoreDetail>(detailJson);
        if (detail.DetailMain is null && detail.ErrCode == NotRegisteredErrCode)
            return null;

        var versionText = detail.DetailMain?.ContentBinaryVersion;
        if (!Version.TryParse(versionText?.Split(' ', 2)[0], out var version))
            throw new InvalidOperationException(
                $"Galaxy Store's page data has no version. ErrCode: {detail.ErrCode}, Version: {versionText}");

        return version;
    }

    [SuppressMessage("ReSharper", "ClassNeverInstantiated.Local")]
    [SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Local")]
    private class StoreDetail
    {
        [JsonPropertyName("DetailMain")]
        public StoreDetailMain? DetailMain { get; init; }

        // the store's code where it has no page for the app; a page has none
        [JsonPropertyName("errCode")]
        public string? ErrCode { get; init; }
    }

    [SuppressMessage("ReSharper", "ClassNeverInstantiated.Local")]
    [SuppressMessage("ReSharper", "UnusedAutoPropertyAccessor.Local")]
    private class StoreDetailMain
    {
        [JsonPropertyName("contentBinaryVersion")]
        public string? ContentBinaryVersion { get; init; }
    }
}
