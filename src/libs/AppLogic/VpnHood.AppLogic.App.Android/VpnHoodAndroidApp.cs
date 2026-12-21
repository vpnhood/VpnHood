using System.Runtime.ExceptionServices;
using Android.Runtime;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Client.Devices.Android;
using VpnHood.Core.Client.Devices.Android.Utils;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.App.Android;

// The app on Android. The OS starts the head's Application in every process of the package - the
// VPN service's and the Quick Settings tile's too - and only the app's own process may build
// anything: so the init params come as a factory, called only there, and a head's configuration
// is never read where it is not needed.

/// <summary>Provides the app on Android, started in the app's own process only.</summary>
/// <remarks>
/// Android starts the head's application in every process of the package, the VPN service's and the Quick Settings
/// tile's too; only the app's own process builds anything, so the init params come as a factory, called only there.
/// Android may also start the app's own process with nobody looking, as for a library's job, so a host sets the process
/// up as its application is created (<see cref="SetUp"/>), and starts the app where something needs it
/// (<see cref="StartAsync"/>). One whose UI needs the app at once does both by <see cref="Init"/>.
/// </remarks>
public class VpnHoodAndroidApp : Singleton<VpnHoodAndroidApp>
{
    // One start or dispose at a time, from the look for the registered host through its registration: two starts at
    // once make one host, which owns the app it made, and a dispose never lands between the look and the start
    private static readonly Lock LifecycleLock = new();

    // the shared start's, which the main thread asks for: never the one above, which the pool holds as the app starts
    private static readonly Lock StartLock = new();
    private static Task<VpnHoodAndroidApp>? _startTask;
    private static Func<AppInitParams>? _initParamsFactory;
    private static bool _isProcessSetUp; // the process's handler and log sinks, which outlive every start
    private readonly VpnHoodApp? _app;
    private readonly bool _isOverOutsideApp;
    private bool _disposed;

    // app: the one this made, which it disposes; null in another process of the package, or where the app was made
    // before, outside this class (isOverOutsideApp). Registered once it holds it, so no other thread finds it half made
    private VpnHoodAndroidApp(VpnHoodApp? app, bool isOverOutsideApp) : base(register: false)
    {
        _app = app;
        _isOverOutsideApp = isOverOutsideApp;
        Register();
    }

    /// <summary>
    /// Sets up the process for the app, its log and the report of an error nobody catches, and starts nothing: the app
    /// starts as <see cref="StartAsync"/> is first called.
    /// </summary>
    /// <param name="initParamsFactory">Makes the head's init params, called only where the app starts.</param>
    /// <remarks>Call it on the main thread as the process's application is created, before any other thread runs.</remarks>
    public static void SetUp(Func<AppInitParams> initParamsFactory)
    {
        _initParamsFactory = initParamsFactory;

        // once a process: a start that failed, or one after a dispose, would add each again
        if (!Interlocked.Exchange(ref _isProcessSetUp, true))
            SetUpProcess();
    }

    /// <summary>
    /// Starts the app as <see cref="Init"/> does, off the calling thread and once for every caller, with the init params
    /// of <see cref="SetUp"/>.
    /// </summary>
    /// <param name="cancellationToken">Ends this caller's wait; the start goes on for the others.</param>
    /// <returns>A task whose result is the app's Android host. It throws what <see cref="Init"/> does.</returns>
    /// <remarks>A start that failed is tried again by the next call.</remarks>
    /// <exception cref="InvalidOperationException">The process has not been set up.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public static Task<VpnHoodAndroidApp> StartAsync(CancellationToken cancellationToken)
    {
        var initParamsFactory = _initParamsFactory ?? throw new InvalidOperationException(
            $"The process has not been set up. Its application must call {nameof(SetUp)} as it is created.");

        // one that has ended gives its host again by a look, or starts the app anew where it failed or its app has gone
        lock (StartLock) {
            if (_startTask is null or { IsCompleted: true })
                _startTask = Task.Run(() => Init(initParamsFactory), CancellationToken.None);

            return _startTask.WaitAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Starts the app, once, in the app's own process; in another process of the package it starts nothing. A second call
    /// gives the host made already.
    /// </summary>
    /// <param name="initParamsFactory">Makes the head's init params, called only where the app starts.</param>
    /// <returns>The app's Android host.</returns>
    /// <remarks>
    /// Calls at the same moment make one host. Where the head made the app itself before, the host owns nothing; once
    /// that app has ended, the next call starts the app. It throws what the app's start throws, as below.
    /// </remarks>
    /// <exception cref="Exception">An ad provider names countries both to include and to exclude.</exception>
    /// <exception cref="OverflowException">A duration in a built-in access key is out of range.</exception>
    /// <exception cref="InvalidDataException">A built-in access key decodes to JSON <c>null</c>.</exception>
    /// <exception cref="System.Text.Json.JsonException">A built-in access key holds no valid access key.</exception>
    /// <exception cref="NotSupportedException">A built-in access key's version is not one the app reads.</exception>
    /// <exception cref="FormatException">
    /// A built-in access key is no valid Base64, or an endpoint or a duration in it is not valid.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The process's or the package's identity cannot be read; or, in the app's own process, Android names no cache folder,
    /// the init params name no storage folder, the platform has no local app data folder, Android names no folder kept out
    /// of backups, or a debug build's storage check fails.
    /// </exception>
    public static VpnHoodAndroidApp Init(Func<AppInitParams> initParamsFactory)
    {
        SetUp(initParamsFactory);
        lock (LifecycleLock)
            return TakeRegistered() ?? Start(initParamsFactory);
    }

    // Under the lock: the registered host, unless it is over an app made outside it that has ended since, which then
    // goes, so the start makes the app again; disposing it touches no app
    private static VpnHoodAndroidApp? TakeRegistered()
    {
        if (!IsInit)
            return null;

        var registered = Instance;
        if (!registered._isOverOutsideApp || VpnHoodApp.IsInit)
            return registered;

        registered.Dispose();
        return null;
    }

    // under the lock
    private static VpnHoodAndroidApp Start(Func<AppInitParams> initParamsFactory)
    {
        // do not init in any process but the app's own: the VPN service's, the tile's, or any other a library adds
        if (!AndroidDevice.IsMainProcess)
            return new VpnHoodAndroidApp(app: null, isOverOutsideApp: false);

        // nor again where the head made the app itself
        if (VpnHoodApp.IsInit)
            return new VpnHoodAndroidApp(app: null, isOverOutsideApp: true);

        var initParams = initParamsFactory();
        var storagePath = initParams.ResolveStoragePath();
        var noBackupStoragePath = initParams.ResolveNoBackupStoragePath(
            Application.Context.NoBackupFilesDir?.AbsolutePath ??
            throw new InvalidOperationException("Android named no no-backup folder for the app."));

        // before the head's factory, whose providers read the sign-in session at once
#pragma warning disable CS0618 // Type or member is obsolete
        AppStorageMigration.MoveToNoBackup(storagePath, noBackupStoragePath);
#pragma warning restore CS0618 // Type or member is obsolete
        var context = new AppOptionsContext {
            AppId = initParams.AppId,
            AppName = initParams.AppName,
            AppVersion = initParams.AppVersion,
            StoragePath = storagePath,
            NoBackupStoragePath = noBackupStoragePath,
            PackagedAssetProvider = new AndroidAssetProvider(Application.Context)
        };

        var options = initParams.AppOptionsFactory(context);
        if (options.IsDebugMode)
            VerifyStoragePath(storagePath);
        options.DeviceUiProvider ??= new AndroidDeviceUiProvider();
        options.CultureProvider ??= AndroidAppCultureProvider.CreateIfSupported();
        options.DeviceId ??= AndroidUtils.GetDeviceId(Application.Context); //this will be hashed using AppId

        var app = VpnHoodApp.Init(AndroidDevice.Create(), options);
        return new VpnHoodAndroidApp(app, isOverOutsideApp: false);
    }

    private static void SetUpProcess()
    {
        WarmUpRunnables();
        AndroidEnvironment.UnhandledExceptionRaiser += OnUnhandledExceptionRaiser;

        // every process of the package logs to logcat, through its console, and to a debugger; the
        // VPN service's own process gets its log file from its host (VpnServiceHost). Without the
        // time, which logcat stamps on each line
        VhLogger.AddProvider(new ConsoleLoggerProvider(includeTime: false));
        VhLogger.AddProvider(new TraceLoggerProvider(includeTime: false));

        // it throws where the head has set one of its own, which then stays
        VhInvoker.TryInvoke("take the background threads' unhandled exceptions", LogLevel.Warning,
            () => ExceptionHandling.SetUnhandledExceptionHandler(ReportUnhandledException));
    }

    // .NET for Android 11 registers a callback's delegate without a lock (dotnet/android#13894, mended in its servicing
    // of January 2027): of two classes whose run() Java calls, first used on two threads at once, one keeps a delegate
    // that nothing holds, and after the next GC its run() ends the process. One used here, before any other thread
    // runs, sets the delegate all of them share
    private static void WarmUpRunnables()
    {
        using var runnable = new Java.Lang.Runnable(() => { });
    }

    // A Debug build's check that .NET still maps the app's local data to its files folder: a runtime
    // that moved it would start every updated install empty, as Xamarin's files/.local/share once
    // misled the backup rules.
    private static void VerifyStoragePath(string storagePath)
    {
        var filesPath = Application.Context.FilesDir?.AbsolutePath ??
                        throw new InvalidOperationException("Android named no files folder for the app.");
        if (Path.GetDirectoryName(storagePath) != filesPath)
            throw new InvalidOperationException(
                $"The app's storage is not in its files folder. StoragePath: {storagePath}, FilesDir: {filesPath}");
    }

    // An exception nobody catches on a thread of .NET's own, as the pool's, ends the process inside the runtime, by an
    // abort that says nothing to Java: neither Crashlytics nor the store's report learns what it was. Java's handler
    // reports it with its stack and ends the process, as it does for one on the main thread
    private static bool ReportUnhandledException(Exception exception)
    {
        VhLogger.Instance.LogError(exception, "Unhandled exception on a background thread.");
        if (Java.Lang.Thread.CurrentThread() is { } thread)
            Java.Lang.Thread.DefaultUncaughtExceptionHandler?.UncaughtException(thread,
                Java.Lang.Throwable.FromException(exception));

        return false; // where Java's handler came back, the runtime ends the process
    }

    private static void OnUnhandledExceptionRaiser(object? sender, RaiseThrowableEventArgs args)
    {
        // Log the error to your analytics service here
        var exception = args.Exception;
        VhLogger.Instance.LogError(exception, "Unhandled exception in Android environment");
    }

    /// <inheritdoc/>
    /// <remarks>It disposes the app it started, and no other; a second call does nothing.</remarks>
    protected override void Dispose(bool disposing)
    {
        lock (LifecycleLock) {
            if (_disposed)
                return;

            _disposed = true;

            // the app made here, not VpnHoodApp.Instance, which may be a newer start's
            if (disposing)
                _app?.Dispose();

            base.Dispose(disposing);
        }
    }
}
