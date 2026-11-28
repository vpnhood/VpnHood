using Android;
using Android.Content;
using Android.Net;
using Android.OS;
using Android.Views;
using Microsoft.Extensions.Logging;
using Permission = Android.Content.PM.Permission;
using VpnHood.AppLogic.Abstractions.Device;
using VpnHood.AppLogic.Api.Exceptions;
using VpnHood.AppLogic.App.Android.Utils;
using VpnHood.Core.Client.Devices.Android;
using VpnHood.Core.Client.Devices.Android.ActivityEvents;
using VpnHood.Core.Client.Devices.Android.Utils;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.App.Android;

internal class AndroidDeviceUiProvider : IDeviceUiProvider
{
    private const int RequestPostNotificationId = 11;
    private const int RequestLocalNetworkId = 12;
    private TaskCompletionSource<Permission>? _requestPostNotificationsCompletionTask;
    private TaskCompletionSource<Permission>? _requestLocalNetworkCompletionTask;
    private static bool IsTv => AndroidUtils.IsTv();

    // Android 17 keeps an app that targets it off the local network until the person allows Nearby devices. An app
    // that targets less keeps it, and must not ask for it (Android's local network permission guide).
    private static bool IsLocalNetworkRestricted =>
        OperatingSystem.IsAndroidVersionAtLeast(37) &&
        Application.Context.ApplicationInfo?.TargetSdkVersion >= (BuildVersionCodes)37;

    public bool IsQuickLaunchSupported =>
        OperatingSystem.IsAndroidVersionAtLeast(24) && !IsTv;

    public bool IsRequestQuickLaunchSupported =>
        OperatingSystem.IsAndroidVersionAtLeast(33) && !IsTv;

    public bool IsPrivateDnsSettingsSupported =>
        OperatingSystem.IsAndroidVersionAtLeast(28) && !IsTv;

    public bool IsKillSwitchSettingsSupported =>
        OperatingSystem.IsAndroidVersionAtLeast(24) && !IsTv;

    public bool IsAlwaysOnSettingsSupported =>
        OperatingSystem.IsAndroidVersionAtLeast(24) && !IsTv;

    public bool IsRequestNotificationSupported =>
        OperatingSystem.IsAndroidVersionAtLeast(33) && !IsTv;

    // Asked of the system, not derived from IsTv: a television with a browser installed can open a
    // page. See AndroidBrowserUtils for why the answer is not simply "did anything resolve".
    public bool IsWebBrowserSupported => AndroidBrowserUtils.IsExternalBrowserAvailable();

    public bool IsAppNotificationSettingsSupported => !IsTv;
    public bool IsSettingsSupported => !IsTv;
    public bool IsAppSettingsSupported => !IsTv;

    public async Task<bool> RequestQuickLaunch(IUiContext context, CancellationToken cancellationToken)
    {
        var appUiContext = (AndroidUiContext)context;

        if (!IsRequestQuickLaunchSupported)
            throw new NotSupportedException("QuickLaunch is not supported on this device.");

        // request for adding tile
        // result. 0: reject, 1: already granted, 2: granted 
        var resuestTime = DateTime.UtcNow;
        var res = await QuickLaunchTileService
            .RequestAddTile(appUiContext.Activity)
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        if (res <= 0 && DateTime.UtcNow - resuestTime < TimeSpan.FromMilliseconds(1000))
            throw new RequestQuickLaunchException(
                "Unable to add the Quick Launch. Try again later or add it manually.");

        return res > 0;
    }

    public bool? IsNotificationEnabled {
        get {
            var notificationManager =
                (NotificationManager?)Application.Context.GetSystemService(Context.NotificationService);
            return notificationManager?.AreNotificationsEnabled();
        }
    }

    public async Task<bool> RequestNotification(IUiContext context, CancellationToken cancellationToken)
    {
        var appUiContext = (AndroidUiContext)context;

        // check is request supported
        if (!IsRequestNotificationSupported)
            throw new NotSupportedException("RequestNotification is not supported on this device.");

        // check is already granted
        if (appUiContext.Activity.CheckSelfPermission(Manifest.Permission.PostNotifications) == Permission.Granted)
            return true;

        try {
            appUiContext.ActivityEvent.RequestPermissionsResultEvent += OnRequestPermissionsResult;

            // request for notification
            _requestPostNotificationsCompletionTask = new TaskCompletionSource<Permission>();
            appUiContext.Activity.RequestPermissions([Manifest.Permission.PostNotifications],
                RequestPostNotificationId);
            var res = await _requestPostNotificationsCompletionTask.Task
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);

            return res == Permission.Granted;
        }
        finally {
            appUiContext.ActivityEvent.RequestPermissionsResultEvent -= OnRequestPermissionsResult;
        }
    }

    public bool IsLocalNetworkAllowed =>
        !IsLocalNetworkRestricted ||
        Application.Context.CheckSelfPermission(Manifest.Permission.AccessLocalNetwork) == Permission.Granted;

    public bool IsRequestLocalNetworkSupported => IsLocalNetworkRestricted;

    public async Task<bool> RequestLocalNetwork(IUiContext context, bool openSettings,
        CancellationToken cancellationToken)
    {
        var appUiContext = (AndroidUiContext)context;
        if (!IsRequestLocalNetworkSupported)
            throw new NotSupportedException("RequestLocalNetwork is not supported on this device.");

        if (IsLocalNetworkAllowed)
            return true;

        var activity = appUiContext.Activity;
        var requestTime = DateTime.UtcNow;
        Permission result;
        try {
            appUiContext.ActivityEvent.RequestPermissionsResultEvent += OnRequestPermissionsResult;
            _requestLocalNetworkCompletionTask = new TaskCompletionSource<Permission>();
            activity.RequestPermissions([Manifest.Permission.AccessLocalNetwork], RequestLocalNetworkId);
            result = await _requestLocalNetworkCompletionTask.Task
                .WaitAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        finally {
            appUiContext.ActivityEvent.RequestPermissionsResultEvent -= OnRequestPermissionsResult;
        }

        if (result == Permission.Granted)
            return true;

        // Once the person refused twice, the system answers no at once and shows nothing: only the app's page in its
        // settings turns it on then. That page opens only for an Allow the person pressed: a screen that asks as it
        // opens would otherwise leave the app for the settings by itself. A no the person has just given opens nothing.
        if (openSettings && DateTime.UtcNow - requestTime < TimeSpan.FromSeconds(1) &&
            !activity.ShouldShowRequestPermissionRationale(Manifest.Permission.AccessLocalNetwork))
            TryOpenAppDetailsSettings(activity);

        return false;
    }

    // A TV has the page too, which OpenAppSettings leaves out for its other uses; a device without one opens nothing.
    private static void TryOpenAppDetailsSettings(Activity activity)
    {
        try {
            var intent = new Intent(global::Android.Provider.Settings.ActionApplicationDetailsSettings);
            intent.SetData(global::Android.Net.Uri.FromParts("package", activity.PackageName, null));
            if (activity.PackageManager is { } packageManager && intent.ResolveActivity(packageManager) != null)
                activity.StartActivity(intent);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not open the app's page in the system's settings.");
        }
    }

    public void OpenKillSwitchSettings(IUiContext context)
    {
        if (!IsKillSwitchSettingsSupported)
            throw new NotSupportedException("SystemKillSwitchSettings is not supported on this device.");

        var appUiContext = (AndroidUiContext)context;
        var intent = new Intent(global::Android.Provider.Settings.ActionVpnSettings);
        appUiContext.Activity.StartActivity(intent);
    }

    public void OpenAlwaysOnSettings(IUiContext context)
    {
        if (!IsAlwaysOnSettingsSupported)
            throw new NotSupportedException("SystemAlwaysOnSettings is not supported on this device.");

        var appUiContext = (AndroidUiContext)context;
        var intent = new Intent(global::Android.Provider.Settings.ActionVpnSettings);
        appUiContext.Activity.StartActivity(intent);
    }

    public void OpenSettings(IUiContext context)
    {
        if (!IsSettingsSupported)
            throw new NotSupportedException("SystemSettings is not supported on this device.");

        var appUiContext = (AndroidUiContext)context;
        var intent = new Intent(global::Android.Provider.Settings.ActionSettings);
        appUiContext.Activity.StartActivity(intent);
    }

    public void OpenAppSettings(IUiContext context)
    {
        if (!IsAppSettingsSupported)
            throw new NotSupportedException("AppSystemSettings is not supported on this device.");

        var appUiContext = (AndroidUiContext)context;
        var intent = new Intent(global::Android.Provider.Settings.ActionApplicationDetailsSettings);
        intent.SetData(global::Android.Net.Uri.FromParts("package", appUiContext.Activity.PackageName, null));
        appUiContext.Activity.StartActivity(intent);
    }

    public bool IsShareSupported => !IsTv;

    // As a file, never as Intent.ExtraText: ReportFileProvider says why.
    public void ShareFile(IUiContext uiContext, string fileName, byte[] content)
    {
        if (!IsShareSupported)
            throw new NotSupportedException("Sharing is not supported on this device.");

        var activity = ((AndroidUiContext)uiContext).Activity;
        var intent = new Intent(Intent.ActionSend);
        intent.SetType("text/plain");
        intent.PutExtra(Intent.ExtraSubject, fileName);
        intent.PutExtra(Intent.ExtraStream, ReportFileProvider.SaveAndGetUri(activity, fileName, content));
        intent.AddFlags(ActivityFlags.GrantReadUriPermission);
        activity.StartActivity(Intent.CreateChooser(intent, fileName));
    }

    public void OpenAppNotificationSettings(IUiContext context)
    {
        if (!IsAppNotificationSettingsSupported)
            throw new NotSupportedException("AppSystemNotificationSettings is not supported on this device.");

        var appUiContext = (AndroidUiContext)context;
        if (OperatingSystem.IsAndroidVersionAtLeast(26)) {
            var intent = new Intent(global::Android.Provider.Settings.ActionAppNotificationSettings);
            intent.PutExtra(global::Android.Provider.Settings.ExtraAppPackage, appUiContext.Activity.PackageName);
            appUiContext.Activity.StartActivity(intent);
        }
        else {
            var intent = new Intent(global::Android.Provider.Settings.ActionAppNotificationSettings);
            intent.PutExtra("app_package", appUiContext.Activity.PackageName);
            intent.PutExtra("app_uid", appUiContext.Activity.ApplicationInfo!.Uid);
            appUiContext.Activity.StartActivity(intent);
        }
    }

    public bool IsProxySettingsSupported => OperatingSystem.IsAndroidVersionAtLeast(21);

    public DeviceProxySettings? GetProxySettings()
    {
        if (!IsProxySettingsSupported)
            return null;

        try {
            var connectivityManager =
                (ConnectivityManager?)Application.Context.GetSystemService(Context.ConnectivityService) ??
                throw new Exception("Could not retrieve ConnectivityManager for proxy settings.");

            // Get active network
            var network =
                connectivityManager.ActiveNetwork ??
                throw new Exception("Could not retrieve active network for proxy settings.");

            var linkProperties =
                connectivityManager.GetLinkProperties(network) ??
                throw new Exception("Could not retrieve LinkProperties for proxy settings.");

            var httpProxy = linkProperties.HttpProxy;
            if (httpProxy?.Host is null) {
                VhLogger.Instance.LogDebug("No HTTP proxy configured.");
                return null;
            }

            // Get exclusion list
            var exclusionList = httpProxy.GetExclusionList()?.ToArray() ?? [];
            return new DeviceProxySettings {
                ProxyUrl = new UriBuilder(
                    scheme: "http://", host: httpProxy.Host, portNumber: httpProxy.Port).Uri,
                PacFileUrl = httpProxy.PacFileUrl?.ToString()?.Trim(),
                ExcludeDomains = exclusionList
            };
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Error retrieving proxy settings.");
            return null;
        }
    }

    public PrivateDns? GetPrivateDns()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(28)) // < 28
            return null;

        var connectivityManager = (ConnectivityManager?)Application.Context
            .GetSystemService(Context.ConnectivityService);

        // get active network
        var network = connectivityManager?.ActiveNetwork;
        if (connectivityManager is null) {
            VhLogger.Instance.LogDebug("Could not retrieve active network for PrivateDns.");
            return null;
        }

        var linkProperties = connectivityManager.GetLinkProperties(network);
        if (linkProperties is null) {
            VhLogger.Instance.LogDebug("Could not retrieve LinkProperties for PrivateDns.");
            return null;
        }

        // Note: Provider is non-null only in strict "hostname" mode.
        return new PrivateDns {
            IsActive = linkProperties.IsPrivateDnsActive,
            Provider = linkProperties.PrivateDnsServerName
        };
    }

    public SystemBarsInfo GetBarsInfo(IUiContext uiContext)
    {
        // check is request supported for WindowInsets.Type.SystemBars()
        if (!OperatingSystem.IsAndroidVersionAtLeast(30))
            return SystemBarsInfo.Default;

        // get system bars info
        var appUiContext = (AndroidUiContext)uiContext;
        var contentRoot = appUiContext.Activity.Window?.DecorView;
        var rect = contentRoot?.RootWindowInsets?.GetInsets(WindowInsets.Type.SystemBars());

        return rect == null
            ? SystemBarsInfo.Default
            : new SystemBarsInfo {
                TopHeight = rect.Top,
                BottomHeight = rect.Bottom
            };
    }

    public Task KeepScreenOn(IUiContext uiContext, bool value)
    {
        var activity = ((AndroidUiContext)uiContext).Activity;
        return AndroidUtils.RunOnUiThread(activity, () => {
            if (value)
                activity.Window?.AddFlags(WindowManagerFlags.KeepScreenOn);
            else
                activity.Window?.ClearFlags(WindowManagerFlags.KeepScreenOn);
        });
    }

    private void OnRequestPermissionsResult(object? sender, RequestPermissionsResultArgs e)
    {
        if (e.RequestCode == RequestLocalNetworkId) {
            // a request the system canceled comes back with no result, which is no
            var localNetworkIndex = Array.IndexOf(e.Permissions, Manifest.Permission.AccessLocalNetwork);
            _requestLocalNetworkCompletionTask?.TrySetResult(localNetworkIndex != -1 && localNetworkIndex < e.GrantResults.Length
                ? e.GrantResults[localNetworkIndex]
                : Permission.Denied);
            return;
        }

        if (e.RequestCode != RequestPostNotificationId)
            return;

        var postNotificationsIndex = Array.IndexOf(e.Permissions, Manifest.Permission.PostNotifications);
        if (postNotificationsIndex != -1 && _requestPostNotificationsCompletionTask != null)
            _requestPostNotificationsCompletionTask.TrySetResult(e.GrantResults[postNotificationsIndex]);
    }
}