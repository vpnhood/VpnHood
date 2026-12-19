using Android;
using Android.Content;
using Android.Content.PM;
using Android.Graphics.Drawables;
using Android.OS;
using Android.Service.QuickSettings;
using Java.Util.Functions;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.Abstractions.Exceptions;
using VpnHood.Core.Client.Devices.Android;
using VpnHood.Core.Client.Devices.Android.Utils;
using VpnHood.Core.Client.VpnServices.Manager;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.AppLogic.Abstractions.UiContexts;

namespace VpnHood.AppLogic.App.Android;

// A passive tile running in its own lightweight process. It never touches VpnHoodApp: state and
// disconnect go through VpnServiceManager, which reads the vpn.status file first and only talks
// to the service over the message channel when the file says it is running (a dormant binding
// that cannot start the service), so querying while the service is stopped simply reads as not
// connected. A tap either disconnects, starts the VPN service with its last configuration (the
// always-on bootstrap), or — when no configuration exists — opens the main app. A start whose server
// asks for an ad opens the main app too, to show it.
//
// Deliberately PASSIVE (no MetaDataActiveTile): a passive tile gets a listening window on every
// Quick Settings open, so it re-queries and self-heals there — even after the VPN process was
// killed without a trace. An active tile paints only what was last pushed: the VPN service would
// have to nudge it via RequestListeningState on every state change (cross-layer discovery plus
// debouncing, and each nudge spawns this process with nobody watching), yet after a crash no
// final nudge ever comes and the tile would show Connected until tapped. The passive cost — one
// tile-process spawn per panel open — is acceptable and shrinks further with AOT.

/// <summary>
/// Provides the Quick Settings tile that connects and disconnects the VPN, in a lightweight process of its own but in a
/// debug build.
/// </summary>
/// <remarks>
/// Its callbacks never touch the app: a tap disconnects the VPN service, starts it with its last configuration, or opens
/// the app where there is none or the server asks for an ad. It is a passive tile, which reads the state again each time
/// the panel opens.
/// </remarks>
[Service(
    // Android keeps a user's added tile by this Java name. The generated default hashes the namespace
    // and the assembly name, so it is pinned to the name the tile shipped under (VpnHood.AppLib.Droid.Common
    // in VpnHood.AppLib.Android.Common): renaming either must never drop the tile.
    Name = "crc64b220724eeef25bf1.QuickLaunchTileService",
#if !DEBUG
    Process = ProcessName,
#endif
    Permission = Manifest.Permission.BindQuickSettingsTile, Icon = "@drawable/" + IconResourceName, Enabled = true,
    Exported = true)]
[MetaData(MetaDataToggleableTile, Value = "true")]
[IntentFilter([ActionQsTile])]
public class QuickLaunchTileService : TileService
{
    /// <summary>The name of the tile's process.</summary>
    internal const string ProcessName = ":vpnhood_tile";
    private const string IconResourceName = "notification"; // the app's white glyph, as its notifications show

    // left open at the destroy, after which a tap's work may still post
    private readonly Handler _mainHandler = new(Looper.MainLooper!);

    // Made at the first need and off the main thread: it reads the VPN service's files, and on a weak phone that and
    // the loading of its code took over 20 seconds in this service's constructor, which Android ends as an ANR
    private readonly Lazy<Task<VpnServiceManager>> _vpnServiceManager = new(() =>
        Task.Run(() => new VpnServiceManager(AndroidDevice.Create(), eventWatcherInterval: null)));

    private CancellationTokenSource? _listeningCts;
    private Task _taps = Task.CompletedTask; // the taps' work so far, which never fails
    private bool _isTapWaiting; // for the manager, while it is being made

    // what the tile shows while the service is starting or stopping, for immediate feedback; None shows the real state
    private volatile ClientState _overrideClientState = ClientState.None;

    /// <summary>
    /// Gets a value indicating whether this process is the tile's, by its whole name: the package's and the tile's
    /// suffix.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The process's name, or the app's package name, cannot be read.
    /// </exception>
    public static bool IsTileProcess => AndroidDevice.CurrentProcessName == (Application.Context.PackageName ??
        throw new InvalidOperationException("The Android context has no package name.")) + ProcessName;

    /// <inheritdoc/>
    public override void OnCreate()
    {
        base.OnCreate();
        VhLogger.Instance.LogDebug("QuickLaunchTileService has been created.");
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Where binding fails as the system UI that bound the tile has died, it gives no binder, as Android 13 and later do, and
    /// the system UI binds the tile again when it needs it.
    /// </remarks>
    public override IBinder? OnBind(Intent? intent)
    {
        try {
            return base.OnBind(intent);
        }
        catch (Java.Lang.RuntimeException ex) when (ex.Cause is RemoteException) {
            VhLogger.Instance.LogWarning(ex, "Could not reach the system UI that bound the Quick Launch tile.");
            return null;
        }
    }

    /// <inheritdoc/>
    public override void OnDestroy()
    {
        _listeningCts?.TryCancel();
        _listeningCts?.Dispose();
        _listeningCts = null;
        _ = Task.Run(DisposeVpnServiceManager);
        base.OnDestroy();
    }

    /// <inheritdoc/>
    public override void OnTileAdded()
    {
        VhLogger.Instance.LogDebug("OnTileAdded is requested.");
        base.OnTileAdded();
    }

    /// <inheritdoc/>
    public override void OnTileRemoved()
    {
        VhLogger.Instance.LogDebug("OnTileRemoved is requested.");
        base.OnTileRemoved();
    }

    /// <inheritdoc/>
    /// <remarks>It keeps the tile live while the Quick Settings panel is open.</remarks>
    public override void OnStartListening()
    {
        base.OnStartListening();
        _listeningCts?.TryCancel();
        _listeningCts?.Dispose();
        _listeningCts = new CancellationTokenSource();

        // on the pool from its start: with the manager made, its wait would go on here, on the main thread
        var cancellationToken = _listeningCts.Token;
        _ = Task.Run(() => PollWhileListening(cancellationToken), cancellationToken);
    }

    /// <inheritdoc/>
    public override void OnStopListening()
    {
        _listeningCts?.TryCancel();
        base.OnStopListening();
    }

    // It does not stop the service. A tap first: the person may close the panel, at which Android destroys this
    // service, while the manager the tap waits for is still being made
    private async Task DisposeVpnServiceManager()
    {
        try {
            await _taps.ConfigureAwait(false);
            if (_vpnServiceManager.IsValueCreated)
                (await _vpnServiceManager.Value.ConfigureAwait(false)).Dispose();
        }
        catch (Exception ex) {
            VhLogger.Instance.LogDebug(ex, "Could not close the Quick Launch tile's VPN service manager.");
        }
    }

    // keep the tile live while the Quick Settings panel is open; the tile process is tiny and
    // stops polling the moment the panel closes
    private async Task PollWhileListening(CancellationToken cancellationToken)
    {
        try {
            var vpnServiceManager = await _vpnServiceManager.Value.ConfigureAwait(false);
            while (!cancellationToken.IsCancellationRequested) {
                RefreshTile(vpnServiceManager);
                await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken).ConfigureAwait(false);
            }
        }
        catch (System.OperationCanceledException) {
            // the listening window is over
        }
        catch (Exception ex) {
            VhLogger.Instance.LogDebug(ex, "Could not refresh the Quick Launch tile.");
        }
    }

    // On any thread: it reads the state here, and leaves the main thread the tile alone
    private void RefreshTile(VpnServiceManager vpnServiceManager)
    {
        var connectionInfo = vpnServiceManager.ConnectionInfo;

        // override the client state while the service is stopping to effect immediate visual feedback;
        // otherwise report the real state so a dead or reconnecting session never reads as Connected
        var overrideClientState = _overrideClientState;
        var clientState = overrideClientState != ClientState.None ? overrideClientState : connectionInfo.ClientState;
        if (vpnServiceManager.IsStopping)
            clientState = ClientState.Disconnecting;
        var qsStateDescription = clientState.ToString();
        var qsLabel = connectionInfo.SessionName ?? AndroidUtils.GetAppName(Application.Context);
        var qsState = clientState is ClientState.None or ClientState.Disposed or ClientState.Disconnecting
            ? TileState.Inactive : TileState.Active;

        _mainHandler.Post(() => {
            if (QsTile is { } qsTile)
                UpdateTile(qsTile, qsState, qsLabel, qsStateDescription);
        });
    }

    private static void UpdateTile(Tile tile, TileState state, string? label, string? stateDescription)
    {
        // avoid unnecessary updates that would trigger a tile animation
        if (tile.State == state && tile.Label == label &&
            (!OperatingSystem.IsAndroidVersionAtLeast(30) || tile.StateDescription == stateDescription)) {
            return;
        }

        tile.State = state;
        tile.Label = label;
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
            tile.StateDescription = stateDescription;
        tile.UpdateTile();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// A tap disconnects, starts the VPN service with its last configuration, or opens the app where there is none or the
    /// server asks for an ad.
    /// </remarks>
    public override void OnClick()
    {
        // one tap at a time while the manager is being made: nothing has shown yet, so a person taps again
        if (Interlocked.Exchange(ref _isTapWaiting, true))
            return;

        // on the pool, as the poll
        _taps = Task.WhenAll(_taps, Task.Run(TryClick));
    }

    private async Task<VpnServiceManager> GetManagerForTap()
    {
        try {
            return await _vpnServiceManager.Value.ConfigureAwait(false);
        }
        finally {
            Volatile.Write(ref _isTapWaiting, false);
        }
    }

    private async Task TryClick()
    {
        try {
            var vpnServiceManager = await GetManagerForTap().ConfigureAwait(false);
            if (!vpnServiceManager.IsConfigured) {
                // no configuration yet; only the main app can create one
                _mainHandler.Post(LaunchMainApp);
                return;
            }

            if (vpnServiceManager.IsStarted) {
                _overrideClientState = ClientState.Disconnecting;
                RefreshTile(vpnServiceManager);
                await vpnServiceManager.TryStop().ConfigureAwait(false);
                return;
            }

            // start the VPN service with its last configuration — the same bootstrap always-on uses.
            // Starting a foreground service from a tile tap is within the FGS exemptions
            _overrideClientState = ClientState.Initializing;
            RefreshTile(vpnServiceManager);
            await StartFromLastConfig(vpnServiceManager).ConfigureAwait(false);
        }
        catch (UserCanceledException ex) {
            VhLogger.Instance.LogDebug(ex, "The person canceled the connect the Quick Launch tile asked for.");
        }
        catch (Exception ex) {
            AndroidUtils.ShowToast(ex.Message);
        }
        finally {
            _overrideClientState = ClientState.None;
        }
    }

    // A server that asks for an ad needs the app to show it: once the session waits for one, the tile
    // opens the app, which shows the ad, and stops waiting for the connection itself. No deadline of its
    // own: the wait ends when the session connects, fails or waits for an ad, and finding a server alone
    // may take longer than any patience a tap could have (the app allows a connect minutes).
    private async Task StartFromLastConfig(VpnServiceManager vpnServiceManager)
    {
        using var adWaitCts = new CancellationTokenSource();
        EventHandler stateChanged = (_, _) => {
            if (vpnServiceManager.ConnectionInfo.ClientState is ClientState.WaitingForAd)
                // a handler under way may outlive the using: the wait is over then, and TryCancel takes a disposed source
                // ReSharper disable once AccessToDisposedClosure
                adWaitCts.TryCancel();
        };

        vpnServiceManager.StateChanged += stateChanged;
        try {
            // the tap has no window of its own; the app's, when one is open, can still ask for the VPN permission
            await vpnServiceManager.StartFromLastConfig(AppUiContext.Context, adWaitCts.Token).ConfigureAwait(false);
        }
        catch (System.OperationCanceledException) when (adWaitCts.IsCancellationRequested) {
            _mainHandler.Post(LaunchMainApp);
        }
        finally {
            vpnServiceManager.StateChanged -= stateChanged;
        }
    }

    private void LaunchMainApp()
    {
        var appName = AndroidUtils.GetAppName(Application.Context);
        var launchIntent = PackageManager?.GetLaunchIntentForPackage(PackageName!);
        if (launchIntent == null) {
            AndroidUtils.ShowToast($"VPN is not configured yet. Please open {appName} first.");
            return;
        }

        try {
            launchIntent.AddFlags(ActivityFlags.NewTask);
            if (OperatingSystem.IsAndroidVersionAtLeast(34)) {
                var pendingIntent = PendingIntent.GetActivity(this, requestCode: 0, launchIntent,
                    PendingIntentFlags.Immutable);
                if (pendingIntent != null)
                    StartActivityAndCollapse(pendingIntent);
            }
            else {
                StartActivityAndCollapse(launchIntent);
            }
        }
        catch (Exception ex) {
            VhLogger.Instance.LogDebug(ex, "Could not launch the main app from the tile.");
            AndroidUtils.ShowToast($"VPN is not configured yet. Please open {appName} first.");
        }
    }

    private class AddTileServiceHandler(TaskCompletionSource<int> taskCompletionSource)
        : Java.Lang.Object, IConsumer
    {
        public void Accept(Java.Lang.Object? obj)
        {
            obj ??= 0;
            taskCompletionSource.TrySetResult((int)obj);
        }
    }

    /// <summary>Asks the person to add the tile to Quick Settings.</summary>
    /// <param name="context">The context to ask from.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests: a cancel ends the wait, never
    /// the system's prompt, which has no cancel.</param>
    /// <returns>
    /// A task whose result is the system's answer code, or 0 where the system has no status bar service or main executor.
    /// </returns>
    /// <remarks>Where the app has started, it marks the prompt as asked in the app's settings, so the app does not ask again.</remarks>
    /// <exception cref="ArgumentNullException">The context has no resources, package manager or package name.</exception>
    /// <exception cref="System.OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    internal static Task<int> RequestAddTile(Context context, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // the user is being prompted right now; do not prompt again later. This runs in the app
        // process — the tile process never touches app settings
        if (VpnHoodApp.IsInit && !VpnHoodApp.Instance.Settings.UserSettings.IsQuickLaunchPrompted) {
            VpnHoodApp.Instance.Settings.UserSettings.IsQuickLaunchPrompted = true;
            VpnHoodApp.Instance.Settings.Save();
        }

        // get statusBarManager
        if (context.GetSystemService(StatusBarService) is not StatusBarManager statusBarManager) {
            VhLogger.Instance.LogError("Could not retrieve the StatusBarManager.");
            return Task.FromResult(0);
        }

        if (context.MainExecutor == null) {
            VhLogger.Instance.LogError("Could not retrieve the MainExecutor.");
            return Task.FromResult(0);
        }

        VhLogger.Instance.LogDebug("Creating Tile...");
        ArgumentNullException.ThrowIfNull(context.PackageManager);
        ArgumentNullException.ThrowIfNull(context.PackageName);
        ArgumentNullException.ThrowIfNull(context.Resources);
        var appName = context.PackageManager.GetApplicationLabel(
            context.PackageManager.GetApplicationInfo(context.PackageName, PackageInfoFlags.MetaData));
        var iconId = context.Resources.GetIdentifier(IconResourceName, "drawable", context.PackageName);
        var icon = Icon.CreateWithResource(context, iconId);

        VhLogger.Instance.LogDebug("Calling RequestAddTileService API...");
        var taskCompletionSource = new TaskCompletionSource<int>();
        statusBarManager.RequestAddTileService(
            new ComponentName(context, Java.Lang.Class.FromType(typeof(QuickLaunchTileService))),
            appName, icon,
            context.MainExecutor!,
            new AddTileServiceHandler(taskCompletionSource));

        return taskCompletionSource.Task.WaitAsync(cancellationToken);
    }
}
