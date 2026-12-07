using Android.Gms.Extensions;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Updaters;
using VpnHood.Core.Client.Devices.Android;
using VpnHood.Core.Client.Devices.Android.Utils;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using Xamarin.Google.Android.Play.Core.AppUpdate;
using Xamarin.Google.Android.Play.Core.AppUpdate.Install.Model;

namespace VpnHood.AppLogic.Stores.GooglePlay;

/// <summary>Provides Google Play's update, which Play shows on its own screen, where the person decides.</summary>
/// <remarks>A failed query throws, and so does an update flow Play ends with a failure.</remarks>
public class GooglePlayAppUpdaterProvider : IAppUpdaterProvider
{
    // with Google out of reach Play answers "none" only after minutes, holding the check, and the check
    // after the connect behind it; a reachable Play answers within a second or two
    private static readonly TimeSpan QueryTimeout = TimeSpan.FromSeconds(15);

    private AppUpdateState _state = AppUpdateState.None;

    /// <inheritdoc/>
    /// <remarks>It is <see langword="true"/>: Play's own screen shows the update.</remarks>
    public bool HasOwnScreen => true;

    /// <inheritdoc/>
    /// <remarks>It is <see langword="false"/>: Play installs the update, and stops the app itself.</remarks>
    public bool IsInstalling => false;

    /// <inheritdoc/>
    /// <remarks>
    /// It asks Play, within 15 seconds, and gives since when Play has known the update. It needs the window, as Play's
    /// update flow shows over it.
    /// </remarks>
    public async Task<AppUpdateState> Check(AppRelease? feedRelease, IUiContext? uiContext,
        CancellationToken cancellationToken)
    {
        var appUiContext = (AndroidUiContext)(uiContext ?? throw new UiContextNotAvailableException());
        using var appUpdateManager = AppUpdateManagerFactory.Create(appUiContext.Activity);
        using var appUpdateInfo = await GetAppUpdateInfo(appUpdateManager, cancellationToken).Vhc();

        // Play answers "not available" also with no connection to Google: the service tells the two
        // apart by the connect
        VhLogger.Instance.LogDebug("Checking for Google Play update availability...");
        var updateAvailability = appUpdateInfo.UpdateAvailability();
        if (updateAvailability != UpdateAvailability.UpdateAvailable) {
            VhLogger.Instance.LogDebug(
                "Google Play update is not available. UpdateAvailability: {UpdateAvailability}",
                updateAvailability);
            _state = AppUpdateState.None;
            return _state;
        }

        // the days this phone's Play has known the update: its own update has had that long
        var stalenessDays = appUpdateInfo.ClientVersionStalenessDays()?.IntValue();
        VhLogger.Instance.LogDebug("Google Play update is available. StalenessDays: {StalenessDays}", stalenessDays);
        _state = new AppUpdateState {
            Stage = AppUpdateStage.Available,
            AvailableSince = stalenessDays is null ? null : DateTime.UtcNow.AddDays(-stalenessDays.Value)
        };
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
    /// It starts Play's immediate update flow over the window, and completes once the flow has ended, installed or
    /// dismissed: its completing does not tell that the update was installed.
    /// </remarks>
    /// <exception cref="InvalidOperationException">Play has no update to show, or its update flow failed.</exception>
    public async Task StartUpdate(AppRelease? feedRelease, IUiContext? uiContext,
        CancellationToken cancellationToken)
    {
        var appUiContext = (AndroidUiContext)(uiContext ?? throw new UiContextNotAvailableException());
        if (!await TryStartUpdateFlow(appUiContext, UpdateAvailability.UpdateAvailable, cancellationToken)
                .ConfigureAwait(false))
            throw new InvalidOperationException("Google Play has no update to show.");
    }

    /// <inheritdoc/>
    /// <remarks>It always throws <see cref="NotSupportedException"/>: Play installs on its own screen.</remarks>
    public Task CompleteUpdate(AppRelease? feedRelease, IUiContext? uiContext,
        CancellationToken cancellationToken)
    {
        throw new NotSupportedException("Google Play installs its update on its own screen.");
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It brings back Play's screen for an update the person started and left before it finished, as Google's guide for
    /// immediate updates asks.
    /// </remarks>
    public Task<bool> ResumeUpdate(IUiContext uiContext, CancellationToken cancellationToken)
    {
        return TryStartUpdateFlow((AndroidUiContext)uiContext,
            UpdateAvailability.DeveloperTriggeredUpdateInProgress, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>It is <see langword="false"/>: Play keeps its own automatic update setting.</remarks>
    public bool IsAutomaticUpdateSupported => false;

    /// <inheritdoc/>
    /// <remarks>It always throws <see cref="NotSupportedException"/>.</remarks>
    public Task<bool> IsAutomaticUpdateOn(CancellationToken cancellationToken)
    {
        throw new NotSupportedException("Google Play keeps its own automatic update setting.");
    }

    /// <inheritdoc/>
    /// <remarks>It always throws <see cref="NotSupportedException"/>.</remarks>
    public Task SetAutomaticUpdate(bool isOn, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("Google Play keeps its own automatic update setting.");
    }

    // Play's immediate update screen for an update in that availability; false where Play has none
    private static async Task<bool> TryStartUpdateFlow(AndroidUiContext appUiContext, int availability,
        CancellationToken cancellationToken)
    {
        using var appUpdateManager = AppUpdateManagerFactory.Create(appUiContext.Activity);
        using var appUpdateInfo = await GetAppUpdateInfo(appUpdateManager, cancellationToken).Vhc();
        var updateAvailability = appUpdateInfo.UpdateAvailability();
        if (updateAvailability != availability) {
            VhLogger.Instance.LogDebug(
                "Google Play has no update to show. UpdateAvailability: {UpdateAvailability}",
                updateAvailability);
            return false;
        }

        // check is update type allowed (this needs to publish by api to set)
        //if (!appUpdateInfo.IsUpdateTypeAllowed(AppUpdateType.Immediate)) {
        //    VhLogger.Instance.LogDebug("Google Play immediate update is not allowed.");
        //    return false;
        //}

        // Show Google Play update dialog. Start the flow on the UI thread, then await the Play task
        // here so completion, cancellation and failures flow back to this method (an async lambda
        // would run as async-void: unawaited and crashing the UI thread on error).
        VhLogger.Instance.LogDebug("Google Play update is available, starting update flow...");

        // flexible update requires much more handling; not once the caller has given up, as Play's screen would open
        // with no one waiting for it
        // ReSharper disable AccessToDisposedClosure
        var updateFlowPlayTask = await AndroidUtils.RunOnUiThread(appUiContext.Activity, () => {
                cancellationToken.ThrowIfCancellationRequested();
                return appUpdateManager.StartUpdateFlow(appUpdateInfo, appUiContext.Activity,
                    AppUpdateOptions.NewBuilder(AppUpdateType.Immediate).Build());
            }).ConfigureAwait(false) ??
            throw new InvalidOperationException("Google Play did not start its update flow.");
        // ReSharper restore AccessToDisposedClosure

        // No time limit: the flow lasts as long as Play's screen, which shows only with the app in front. Its result
        // tells a failure apart from an install or a dismissal, each of which ends the flow
        var result = await updateFlowPlayTask.AsAsync<Java.Lang.Integer>().WaitAsync(cancellationToken)
            .ConfigureAwait(false);
        var resultCode = result?.IntValue();
        if (resultCode != (int)Result.Ok && resultCode != (int)Result.Canceled)
            throw new InvalidOperationException(resultCode == ActivityResult.ResultInAppUpdateFailed
                ? "Google Play's update failed."
                : $"Google Play's update flow ended with an unknown result. ResultCode: {resultCode}");

        return true;
    }

    // a TimeoutException is a failed check, which the service takes as Play's "none"
    private static Task<AppUpdateInfo> GetAppUpdateInfo(IAppUpdateManager appUpdateManager,
        CancellationToken cancellationToken)
    {
        return appUpdateManager.GetAppUpdateInfo().AsAsync<AppUpdateInfo>()
            .WaitAsync(QueryTimeout, cancellationToken);
    }
}