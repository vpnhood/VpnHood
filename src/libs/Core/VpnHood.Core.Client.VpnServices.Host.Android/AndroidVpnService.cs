using System.Diagnostics;
using Android;
using Android.Content;
using Android.Content.PM;
using Android.Net;
using Android.Runtime;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.Devices.Android.Utils;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Exceptions;
using VpnHood.Net.Quic.Android;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Sockets;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Net.VpnAdapters.Abstractions;
using VpnHood.Net.VpnAdapters.AndroidTun;
using VpnHood.Core.Client.Devices.Android;
using VpnHood.Core.Client.VpnServices.Host.Android.Messaging;

namespace VpnHood.Core.Client.VpnServices.Host.Android;

// VPN requires TypeSystemExempted:  https://developer.android.com/about/versions/14/changes/fgs-types-required#system-exempted
/// <summary>
/// Represents the VPN service on Android: Android's own VpnService, which runs the VPN service's host, in a process of
/// its own in Release builds, shows its notification, and answers the app over a binder.
/// </summary>
/// <remarks>
/// The app starts it to connect, and Android starts it by itself for always-on; it promotes itself to the foreground
/// at once, as Android requires, and a refused promotion ends the start. The app reaches it by its Java name
/// (<see cref="AndroidDevice.VpnServiceJavaName"/>).
/// </remarks>
[Service(
    // the name the app starts it and binds to it by (AndroidDevice.VpnServiceJavaName)
    Name = AndroidDevice.VpnServiceJavaName,
#if !DEBUG
    Process = AndroidDevice.VpnServiceProcessName,
#endif
    Permission = Manifest.Permission.BindVpnService,
    Exported = false,
    ForegroundServiceType = ForegroundService.TypeSystemExempted
)]
[IntentFilter(["android.net.VpnService"])]
public class AndroidVpnService : VpnService, IVpnServiceHandler
{
    private readonly Lock _notificationLock = new();
    private readonly Lock _hostLock = new();
    private readonly Lock _commandsLock = new();
    private readonly AndroidMessageListener _messageListener = new();
    private readonly VpnServiceStops _stops;
    private VpnServiceHost? _vpnServiceHost;
    private bool _isDestroyed;
    private AndroidVpnNotification? _notification;

    // The starts' and the revoke's work, one after another in their order, off the main thread: a disconnect or a revoke
    // never overtakes a connect still on its way to the host. The starts come on the main thread and the revoke on a
    // binder thread, so it is changed under its lock
    private Task _commands = Task.CompletedTask;

    /// <summary>
    /// The action of the intent that disconnects the service, as its notification's button sends it:
    /// <c>disconnect</c>.
    /// </summary>
    internal const string ActionDisconnect = "disconnect";

    /// <summary>Initializes a new instance of the <see cref="AndroidVpnService"/> class, as Android makes it.</summary>
    public AndroidVpnService()
    {
        _stops = new VpnServiceStops(StopSelf);
        VhLogger.Instance.LogInformation(
            "AndroidVpnService has bee constructed. ProcessId: {ProcessId}", Process.GetCurrentProcess().Id);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It promotes the service to the foreground first, and ends the start where Android refuses. The connect action
    /// connects anew; no action, or Android's own, connects as the system's always-on start; the disconnect action
    /// disconnects.
    /// </remarks>
    [return: GeneratedEnum]
    public override StartCommandResult OnStartCommand(Intent? intent,
        [GeneratedEnum] StartCommandFlags flags, int startId)
    {
        var action = intent?.Action;
        VhLogger.Instance.LogInformation( // logger may not be initialized yet
            "AndroidVpnService OnStartCommand. Action: {Action}, ProcessId: {ProcessId}",
            action, Process.GetCurrentProcess().Id);

        // Promote to the foreground before anything else; it is mandatory after startForegroundService.
        // A refused promotion (e.g. ForegroundServiceStartNotAllowedException) must end the start here:
        // continuing would let the system kill the process ten seconds later with
        // ForegroundServiceDidNotStartInTimeException, and returning Sticky would restart it into the
        // same failure.
        if (!TryPromote()) {
            StopSelf(startId);
            return StartCommandResult.NotSticky;
        }

        // A stop is of a start once promoted, and only once its work has reached the host: Android counts a start as
        // it is asked for, before this method hears of it, so a stop of an older one leaves it running, and stopping
        // the service while a start waits for its promotion crashes the app (ForegroundServiceDidNotStartInTime)
        return action switch {
            // signal start command
            null or "android.net.VpnService" => ProcessConnectAction(startId, forceReconnect: false, alwaysOn: true),
            AndroidDevice.VpnServiceActionConnect => ProcessConnectAction(startId, forceReconnect: true, alwaysOn: false),
            ActionDisconnect => ProcessDisconnectAction(startId),
            _ => ProcessUnknownAction(startId, action)
        };
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The app's message channel gets its binder for its own bind action; any other bind, as the system's
    /// <c>android.net.VpnService</c> one that sets the VPN up, goes to the base.
    /// </remarks>
    /// <returns>The binder for the bind, or <see langword="null"/> where there is none.</returns>
    public override global::Android.OS.IBinder? OnBind(Intent? intent)
    {
        return _messageListener.TryBind(intent) ?? base.OnBind(intent);
    }

    private StartCommandResult ProcessConnectAction(int startId, bool forceReconnect, bool alwaysOn)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(29))
            alwaysOn |= IsAlwaysOn;

        // A connect that began nothing is no stop: an always-on start finds a connection under way, which is the
        // service's, and the host stops the service itself where a connect ends with none
        Enqueue(() => {
            try {
                VhLogger.Instance.LogDebug("Starting VPN service host. AlwaysOn: {AlwaysOn}", alwaysOn);
                var host = GetOrCreateHost();
                if (host == null)
                    return;

                AndroidTlsProvider.EnsureInstalled(); // before the first handshake; after the log
                _stops.BeginConnect(startId);
                _ = host.TryConnect(forceReconnect: forceReconnect, isAlwaysOn: alwaysOn)
                    .ContinueWith(_ => _stops.EndConnect(), TaskScheduler.Default);
            }
            catch (Exception ex) {
                VhLogger.Instance.LogError(ex, "Could not start VPN service host.");
                _stops.Abandon(startId);
            }
        });

        return StartCommandResult.Sticky;
    }

    private StartCommandResult ProcessDisconnectAction(int startId)
    {
        // the session's end stops the service; where nothing runs, this start stops it here, with nothing to disconnect
        Enqueue(() => {
            if (GetHost() is { } host) {
                if (_stops.TryBeginOther(startId))
                    _ = host.TryDisconnectByUser();
            }
            else {
                StopSelf(startId);
            }
        });

        return StartCommandResult.NotSticky;
    }

    private StartCommandResult ProcessUnknownAction(int startId, string action)
    {
        VhLogger.Instance.LogWarning("VpnService received an unknown action: {Action}", action);
        var result = GetHost() is null ? StartCommandResult.NotSticky : StartCommandResult.Sticky;

        // ignored: the host's next stop names it, and where nothing runs this start stops the service here
        Enqueue(() => {
            if (GetHost() is null)
                StopSelf(startId);
            else
                _stops.TryBeginOther(startId);
        });

        return result;
    }

    private void Enqueue(Action command)
    {
        lock (_commandsLock)
            _commands = _commands.ContinueWith(_ => VhInvoker.TryInvoke("handle a command of the VPN service",
                LogLevel.Error, command), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
    }

    private VpnServiceHost? GetHost()
    {
        lock (_hostLock)
            return _vpnServiceHost;
    }

    // The one host, made at the first connect; none once the service is destroyed, whose close has let go of the app's
    // channel the host would listen on
    private VpnServiceHost? GetOrCreateHost()
    {
        lock (_hostLock) {
            if (_isDestroyed)
                return null;

            // a log file of its own only in its own process; in the app's (a Debug build) its lines go to the app's file
            return _vpnServiceHost ??= new VpnServiceHost(
                configFolder: AndroidDevice.GetVpnServiceConfigFolder(),
                dataFolder: AndroidDevice.GetVpnServiceDataFolder(),
                vpnServiceHandler: this,
                socketFactory: new ClientSocketFactory(new SystemSocketFactory(), new AndroidQuicClientFactory()),
                messageListener: _messageListener,
                withLogger: AndroidDevice.IsVpnServiceProcess);
        }
    }

    // the host's stop, once its session has ended with none to follow (VpnServiceStops)
    void IVpnServiceHandler.StopSelf()
    {
        _stops.Ask();
    }

    /// <inheritdoc/>
    /// <remarks>It is the default one.</remarks>
    public VpnHoodClientFactory CreateClientFactory()
    {
        return new VpnHoodClientFactory();
    }

    /// <inheritdoc/>
    public bool CanReconnect => true;

    /// <inheritdoc/>
    /// <remarks>It is AndroidTun's, on this service.</remarks>
    /// <exception cref="ArgumentOutOfRangeException">The settings' queue capacity is less than 1.</exception>
    public IVpnAdapter CreateAdapter(VpnAdapterSettings adapterSettings)
    {
        var adapter = new AndroidVpnAdapter(this, new AndroidVpnAdapterSettings(adapterSettings) {
            AdapterName = adapterSettings.AdapterName,
            Blocking = adapterSettings.Blocking
        });

        // open until the session's client closes it: a stop the host asked for while a connect was under way waits for it
        _stops.AddAdapter(adapter);
        adapter.Disposed += (_, _) => _stops.RemoveAdapter(adapter);
        return adapter;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It shows the state in the foreground notification, promoting the service first where it is not yet, for a
    /// connection on its way up or up, as a session's end may have taken down the notification its next connect's start
    /// put up; a refused promotion is logged. Where there is none, a state on its way down shows nothing: it is a late
    /// word of a session a stop has taken the notification down for.
    /// </remarks>
    public void ShowNotification(ConnectionInfo connectionInfo, CancellationToken cancellationToken)
    {
        if (connectionInfo.ClientState is ClientState.Disconnecting or ClientState.Disposed) {
            lock (_notificationLock)
                _notification?.Update(connectionInfo.ClientState);

            return;
        }

        TryShowNotification(connectionInfo);
    }

    // A start's promotion of the service to the foreground, with a notification made on first use. One already up keeps
    // the state it shows, the session's, which a start that finds a connection under way would otherwise reset. Returns
    // false when the system refused the promotion.
    private bool TryPromote()
    {
        lock (_notificationLock)
            return _notification != null || TryStartForeground() != null;
    }

    // Promotes the service to the foreground on first use, then keeps the notification in step with
    // the connection state; a refused promotion is logged, and the next call tries again. One at a time with
    // StopNotification: start commands come on the main thread and the host's calls on its own, and a
    // notification stopped in between would be updated after its disposal.
    private void TryShowNotification(ConnectionInfo connectionInfo)
    {
        lock (_notificationLock) {
            var notification = _notification ?? TryStartForeground();
            notification?.Update(connectionInfo.ClientState);
        }
    }

    // Builds the notification and promotes the service with it. _notification is assigned only once
    // the system has accepted the promotion, so a failed attempt (the builder, Build() and
    // StartForeground can all throw) leaves nothing behind and the next start command retries.
    // Reports the failure instead of throwing: a throw from OnStartCommand leaves no returned mode
    // and Android would restart the service into a back-off crash loop.
    private AndroidVpnNotification? TryStartForeground()
    {
        VhLogger.Instance.LogDebug("Create and show the notification for the VPN service.");
        try {
            // English and the app's name until the app's localization is read (ApplyLocalization)
            var notification = new AndroidVpnNotification(this, new VpnServiceLocalization(), AndroidUtils.GetAppName(this));
            StartForeground(AndroidVpnNotification.NotificationId, notification.Build());
            _notification = notification;
            _ = Task.Run(() => ApplyLocalization(notification, CancellationToken.None));
            return notification;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not promote the VPN service to the foreground.");
            return null;
        }
    }

    // The localization and the session's name of the app's last connect, which its options file keeps:
    // English before any connect, and the app's name where the app names no session. Read after the
    // promotion and off the main thread: Android's window for the promotion counts from the start request,
    // the process's start included, and a new process's first read takes about half a second (its code
    // loading; a second read, milliseconds) - enough to miss the window on a slow phone's cold start.
    private async Task ApplyLocalization(AndroidVpnNotification notification, CancellationToken cancellationToken)
    {
        try {
            var serviceOptions = await new VpnServiceOptionsFile(AndroidDevice.GetVpnServiceConfigFolder())
                .TryRead(cancellationToken).Vhc();
            if (serviceOptions == null)
                return;

            lock (_notificationLock) {
                if (_notification != notification)
                    return; // stopped since

                notification.SetLocalization(this, serviceOptions.Localization,
                    serviceOptions.ClientOptions.SessionName ?? AndroidUtils.GetAppName(this));
            }
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not apply the app's localization to the VPN service's notification.");
        }
    }

    /// <inheritdoc/>
    /// <remarks>It takes the service out of the foreground and removes its notification.</remarks>
    public void StopNotification()
    {
        lock (_notificationLock) {
            if (_notification == null)
                return;

            VhLogger.Instance.LogDebug("Remove VpnService from foreground and stop the notification.");
            StopForeground(StopForegroundFlags.Remove);

            // clear notification
            _notification.Dispose();
            _notification = null;
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Where the service has a host, it disconnects with a <see cref="VpnServiceRevokedException"/>, as the system or
    /// another VPN app took the VPN; otherwise it does nothing, as each start that made no host stopped itself. It
    /// disconnects at once, as the revoked adapter fails at once and the session's end must tell of the revoke, and again
    /// after the work of the starts before it, as a connect still on its way here undoes the first.
    /// </remarks>
    public override void OnRevoke()
    {
        _ = GetHost()?.TryDisconnect(new VpnServiceRevokedException());
        Enqueue(() => {
            // no host: the base's stopSelf() would stop a start still on its way here too
            var host = GetHost();
            if (host == null)
                return;

            VhLogger.Instance.LogDebug("VpnService is revoked, disconnecting.");
            _ = host.TryDisconnect(new VpnServiceRevokedException());
        });
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It removes the notification, a failure of which is logged, then ends the host and the message channel, whose
    /// closes never fail. A start's work still to come makes no host after it.
    /// </remarks>
    public override void OnDestroy()
    {
        VhLogger.Instance.LogDebug("VpnService is destroying.");
        VhInvoker.TryInvoke("remove the VPN service's notification", LogLevel.Error, StopNotification);

        VpnServiceHost? vpnServiceHost;
        lock (_hostLock) {
            _isDestroyed = true;
            vpnServiceHost = _vpnServiceHost;
            _vpnServiceHost = null;
        }

        // our own closes, which throw nothing (rule 15)
        vpnServiceHost?.Dispose();

        // the host's ApiController disposes the listener; this covers the bind-only case
        _messageListener.Dispose();

        base.OnDestroy();
    }
}