using Android.Content;
using Android.Net;
using Android.OS;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Client.Abstractions.Exceptions;
using VpnHood.Core.Client.Devices.Android.ActivityEvents;
using VpnHood.Core.Client.Devices.Android.InstalledApps;
using VpnHood.Core.Client.Devices.Android.Messaging;
using VpnHood.Core.Client.Devices.Android.Utils;
using VpnHood.Core.Client.Devices.Abstractions;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Client.VpnServices.Abstractions.Exceptions;
using VpnHood.Net.Quic.Android;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Messaging;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Core.Client.Devices.Android;

/// <summary>
/// Represents an Android device as the VPN app sees it: the VPN service is the app's own VpnService, in a process of its
/// own in Release builds, which the app starts and reaches through a binder.
/// </summary>
public class AndroidDevice : IDevice
{
    /// <summary>
    /// The VPN service's Java name, as the app reaches it without referencing it (<c>AndroidVpnService</c>): the
    /// service's <c>[Service]</c> attribute pins it, as the generated default hashes the namespace and the assembly name,
    /// so it is the name the service shipped under.
    /// </summary>
    public const string VpnServiceJavaName = "crc64198439f88d18e1a7.AndroidVpnService";

    /// <summary>The suffix of the VPN service's process, in Release builds: <c>:vpnhood_process</c>.</summary>
    public const string VpnServiceProcessName = ":vpnhood_process";

    /// <summary>The action of the intent that connects the VPN service: <c>connect</c>.</summary>
    public const string VpnServiceActionConnect = "connect";

    // The consent dialog's request codes: each request answers under one of its own, across the process, as the answers
    // come to the activity, which another device on it would share
    private const int RequestVpnPermissionId = 20100;
    private const int RequestVpnPermissionIdCount = 100;
    private static int _vpnPermissionRequestCount;
    private int _vpnPermissionWaitCount;
    private readonly AndroidInstalledApps _installedApps = new();

    /// <inheritdoc/>
    public bool IsBindProcessToVpnSupported => true;

    /// <inheritdoc/>
    public bool IsExcludeAppsSupported => true;

    /// <inheritdoc/>
    public bool IsIncludeAppsSupported => true;

    /// <inheritdoc/>
    public bool IsQuicSupported => AndroidQuicClient.IsSupported;

    /// <inheritdoc/>
    /// <remarks>Always-on is the system's here.</remarks>
    public bool IsAlwaysOnSupported => false;

    /// <inheritdoc/>
    /// <remarks>None: the kill switch is the system's, its "Block connections without VPN".</remarks>
    public IVpnKillSwitch? KillSwitch => null;

    /// <inheritdoc/>
    public string OsInfo { get; } = $"{Build.Manufacturer}: {Build.Model}, Android: {Build.VERSION.Release}";

    /// <inheritdoc/>
    /// <remarks>As Chrome says it: Android's release and the model, and "Mobile" on a phone.</remarks>
    public DeviceUserAgentInfo UserAgentInfo { get; } = new() {
        Platform = $"Linux; Android {Build.VERSION.Release}",
        Model = Build.Model,
        Browser = DeviceUserAgentInfo.GetChromeBrowser(isMobile: AndroidUtils.IsPhone())
    };

    /// <inheritdoc/>
    /// <remarks>It is <see cref="GetVpnServiceConfigFolder"/>'s.</remarks>
    public string VpnServiceConfigFolder => GetVpnServiceConfigFolder();

    /// <inheritdoc/>
    /// <remarks>It is <see cref="GetVpnServiceDataFolder"/>'s.</remarks>
    public string VpnServiceDataFolder => GetVpnServiceDataFolder();

    /// <inheritdoc/>
    public bool IsTv => AndroidUtils.IsTv();

    /// <inheritdoc/>
    public bool IsWaitingForVpnPermission => Volatile.Read(ref _vpnPermissionWaitCount) > 0;

    /// <summary>
    /// Initializes a new instance of the <see cref="AndroidDevice"/> class, in any process but the VPN service's, as
    /// the app's or the tile's.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// This is the VPN service's process, Android gave this process no name, or it named no cache folder for the app.
    /// </exception>
    public AndroidDevice()
    {
        if (IsVpnServiceProcess)
            throw new InvalidOperationException(
                "Cannot create AndroidDevice in the VPN service process.");
    }

    /// <summary>Creates the device, in any process but the VPN service's, as the app's or the tile's.</summary>
    /// <returns>The device.</returns>
    /// <exception cref="InvalidOperationException">
    /// This is the VPN service's process, Android gave this process no name, or it named no cache folder for the app.
    /// </exception>
    public static AndroidDevice Create()
    {
        return new AndroidDevice();
    }

    /// <summary>
    /// Gets the folder of the VPN service's own files: <c>vpn-service</c> in the app's no-backup folder, which Android
    /// never puts in a backup or a transfer.
    /// </summary>
    /// <returns>The folder's path.</returns>
    /// <exception cref="InvalidOperationException">Android names no no-backup folder for the app.</exception>
    public static string GetVpnServiceConfigFolder()
    {
        return Path.Combine(Application.Context.NoBackupFilesDir?.AbsolutePath ??
                            throw new InvalidOperationException("Android named no no-backup folder for the app."), "vpn-service");
    }

    /// <summary>
    /// Gets the folder of the person's proxies: <c>vpn-service</c> beside the app's files, which travel with a backup.
    /// </summary>
    /// <returns>The folder's path.</returns>
    public static string GetVpnServiceDataFolder()
    {
        return Path.Combine(System.Environment.GetFolderPath(System.Environment.SpecialFolder.LocalApplicationData),
            "vpn-service");
    }

    internal static ComponentName VpnServiceComponent => new(Application.Context, VpnServiceJavaName);

    internal static Intent CreateVpnServiceIntent(string action)
    {
        return new Intent(action).SetComponent(VpnServiceComponent);
    }

    /// <inheritdoc/>
    public Task<IReadOnlyList<DeviceAppInfo>> GetInstalledApps(CancellationToken cancellationToken)
    {
        return _installedApps.GetInstalledApps(cancellationToken);
    }

    private async Task PrepareVpnService(IActivityEvent? activityEvent, TimeSpan userIntentTimeout,
        CancellationToken cancellationToken)
    {
        // Grant for permission if OnRequestVpnPermission is registered otherwise let service throw the error
        VhLogger.Instance.LogDebug("Preparing VpnService...");
        using var prepareIntent = VpnService.Prepare(activityEvent?.Activity ?? Application.Context);
        if (prepareIntent == null)
            return; // already prepared

        if (activityEvent == null)
            throw new Exception("Please open the app and grant VPN permission to proceed.");

        // Each request answers under a code of its own, so an earlier one's late answer ends no later wait. The answer
        // comes on the UI thread, where the connect's continuation would run inline
        var requestCode = RequestVpnPermissionId +
                          Interlocked.Increment(ref _vpnPermissionRequestCount) % RequestVpnPermissionIdCount;

        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        EventHandler<ActivityResultEventArgs> onResult = (_, e) => {
            if (e.RequestCode == requestCode)
                answer.TrySetResult(e.ResultCode == Result.Ok);
        };

        // An activity ended under its dialog takes no answer, and its process may then be frozen past the time limit. The
        // dialog is closed while the activity can still name it, after the wait is settled
        EventHandler onDestroy = (_, _) => {
            answer.TrySetException(new UserCanceledException("The app's window closed before VPN permission was given."));
            FinishConsentDialog(activityEvent, requestCode);
        };

        activityEvent.ActivityResultEvent += onResult;
        activityEvent.DestroyEvent += onDestroy;
        Interlocked.Increment(ref _vpnPermissionWaitCount);
        try {
            VhLogger.Instance.LogDebug("Requesting user consent...");
            activityEvent.Activity.StartActivityForResult(prepareIntent, requestCode);

            // a cancel stays one: a delay that the cancel ended was taken for the time's end
            bool isGranted;
            try {
                isGranted = await answer.Task.WaitAsync(userIntentTimeout, cancellationToken).Vhc();
            }
            catch (TimeoutException ex) {
                throw new TimeoutException("Could not grant VPN permission in the given time.", ex);
            }

            if (!isGranted)
                throw new UserCanceledException("VPN permission has been rejected.");
        }
        finally {
            Interlocked.Decrement(ref _vpnPermissionWaitCount);
            activityEvent.ActivityResultEvent -= onResult;
            activityEvent.DestroyEvent -= onDestroy;

            // the dialog a cancel or the time limit left up goes too; an answered one is gone already
            FinishConsentDialog(activityEvent, requestCode);
        }
    }

    // a cleanup: its failure is logged, and neither ends a wait nor replaces its outcome
    private static void FinishConsentDialog(IActivityEvent activityEvent, int requestCode)
    {
        VhInvoker.TryInvoke("close the VPN consent dialog", LogLevel.Debug,
            () => activityEvent.Activity.FinishActivity(requestCode));
    }

    /// <inheritdoc/>
    public Task RequestVpnService(IUiContext? uiContext, TimeSpan timeout, CancellationToken cancellationToken)
    {
        // prepare vpn service
        var androidUiContext = (AndroidUiContext?)uiContext;
        return PrepareVpnService(androidUiContext?.ActivityEvent, timeout, cancellationToken);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It starts the VPN service with the connect action: plainly, as Android allows while the app is in use, or, where
    /// Android refuses that from the background, as a foreground service. It asks no permission:
    /// <see cref="RequestVpnService"/> does, which a null capture skips, as it would end another app's VPN.
    /// </remarks>
    public Task StartVpnService(CancellationToken cancellationToken)
    {
        var intent = CreateVpnServiceIntent(VpnServiceActionConnect);
        intent.PutExtra("manual", true);
        return StartService(intent) != null
            ? Task.CompletedTask
            : throw new VpnServiceException("Could not start AndroidVpnService.");
    }

    /// <inheritdoc/>
    /// <remarks>It is 40 seconds, as a weak phone may take over 20 to bring up the service's process.</remarks>
    public TimeSpan StartVpnServiceTimeout => TimeSpan.FromSeconds(40);

    // The service puts itself in the foreground either way. StartForegroundService gives it 5 seconds for that on
    // Android 8 and 10 on 9 to 12, its process's start included, which takes longer on a slow phone: Android then ended
    // the service, and often crashed the app too, under the person's eyes. A plain start has no such limit
    private static ComponentName? StartService(Intent intent)
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26))
            return Application.Context.StartService(intent);

        try {
            return Application.Context.StartService(intent);
        }
        catch (Java.Lang.IllegalStateException ex) {
            VhLogger.Instance.LogDebug(ex,
                "Android refuses a plain start of the VPN service from the background. Starting it in the foreground.");
            return Application.Context.StartForegroundService(intent);
        }
    }

    /// <inheritdoc/>
    /// <remarks>Android's own figures, from its activity manager.</remarks>
    public DeviceMemInfo? MemInfo {
        get {
            var activityManager = (ActivityManager?)Application.Context.GetSystemService(Context.ActivityService);
            if (activityManager == null)
                return null;

            // Get memory info
            var memoryInfo = new ActivityManager.MemoryInfo();
            activityManager.GetMemoryInfo(memoryInfo);

            var totalMemory = memoryInfo.TotalMem; // Total memory in bytes
            var availableMemory = memoryInfo.AvailMem; // Available memory in bytes
            return new DeviceMemInfo {
                AvailableMemory = availableMemory,
                TotalMemory = totalMemory
            };
        }
    }

    /// <summary>Gets this process's name: Android's word for it from Android 9, else the kernel's copy of it.</summary>
    /// <exception cref="InvalidOperationException">Android gave this process no name.</exception>
    public static string CurrentProcessName {
        get {
            // Both answers come from inside the process: Android 9 and later say it; the kernel's copy of
            // the same name - written before any Application code runs, then null padding - answers before
            // that and whenever Android does not. An unnamed process would read as the app's own, so it throws.
            if (OperatingSystem.IsAndroidVersionAtLeast(28) && Application.ProcessName is { Length: > 0 } processName)
                return processName;

            var name = File.ReadAllText("/proc/self/cmdline").Split('\0')[0];
            return name.Length > 0 ? name : throw new InvalidOperationException("Android gave this process no name.");
        }
    }

    /// <summary>
    /// Gets a value indicating whether this process is the VPN service's, by its whole name: the package's and
    /// <see cref="VpnServiceProcessName"/>.
    /// </summary>
    /// <exception cref="InvalidOperationException">The process, or the app's context, has no name.</exception>
    public static bool IsVpnServiceProcess =>
        AndroidProcessName.Is(CurrentProcessName, PackageName, VpnServiceProcessName);

    /// <summary>
    /// Gets a value indicating whether this process is the app's own: the one named after the package.
    /// </summary>
    /// <remarks>
    /// Every other process — the VPN service's, the tile's, any a library declares — carries a suffix, so a head must not
    /// rename its application's process (<c>[Application(Process = ...)]</c>).
    /// </remarks>
    /// <exception cref="InvalidOperationException">The process, or the app's context, has no name.</exception>
    public static bool IsMainProcess => CurrentProcessName == PackageName;

    private static string PackageName => Application.Context.PackageName ??
        throw new InvalidOperationException("The Android context has no package name.");

    /// <inheritdoc/>
    /// <remarks>It is a binder client, with a dormant binding to the VPN service.</remarks>
    public IMessageClient CreateMessageClient()
    {
        return new AndroidMessageClient();
    }

    private static IEnumerable<(Network, NetworkCapabilities)> GetNetworkWithCapabilities(
        ConnectivityManager connectivityManager)
    {
        var networks = connectivityManager.GetAllNetworks();
        foreach (var network in networks) {
            var capabilities = connectivityManager.GetNetworkCapabilities(network);
            if (capabilities != null &&
                capabilities.HasCapability(NetCapability.Internet) &&
                capabilities.HasCapability(NetCapability.Validated) &&
                capabilities.HasCapability(NetCapability.NotVpn))
                yield return (network, capabilities);
        }
    }

    /// <inheritdoc/>
    /// <remarks>A binding Android refuses throws, as it would otherwise leave the process where it was.</remarks>
    public void BindProcessToVpn(bool value)
    {
        var connectivityManager =
            (ConnectivityManager?)Application.Context.GetSystemService(Context.ConnectivityService) ??
            throw new InvalidOperationException("Android has no connectivity service.");

        // null is system default which is VPN if connected to VPN otherwise it is the default network
        if (value) {
            VhLogger.Instance.LogDebug("Binding process to the default network...");
            if (!connectivityManager.BindProcessToNetwork(null))
                throw new InvalidOperationException("Android refused to bind the process to the default network.");

            return;
        }

        VhLogger.Instance.LogDebug("Binding process to a non VPN network...");
        var netCaps = GetNetworkWithCapabilities(connectivityManager).ToArray();
        var network =
            netCaps.FirstOrDefault(x => x.Item2.HasTransport(TransportType.Ethernet)).Item1 ??
            netCaps.FirstOrDefault(x => x.Item2.HasTransport(TransportType.Wifi)).Item1 ??
            netCaps.FirstOrDefault(x => x.Item2.HasTransport(TransportType.Usb)).Item1 ??
            netCaps.FirstOrDefault(x => x.Item2.HasTransport(TransportType.Satellite)).Item1 ??
            netCaps.FirstOrDefault(x => x.Item2.HasTransport(TransportType.Bluetooth)).Item1 ??
            netCaps.FirstOrDefault(x => x.Item2.HasTransport(TransportType.Cellular)).Item1 ??
            throw new Exception("Could not find any non VPN network.");

        if (!connectivityManager.BindProcessToNetwork(network))
            throw new InvalidOperationException("Android refused to bind the process to a network outside the VPN.");
    }

    /// <summary>Does nothing: Android owns the VPN service's lifetime.</summary>
    public void Dispose()
    {
    }
}