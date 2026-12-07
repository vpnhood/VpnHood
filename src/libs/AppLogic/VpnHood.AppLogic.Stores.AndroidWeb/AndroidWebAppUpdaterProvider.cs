using System.Runtime.InteropServices;
using Android.App;
using Android.Content;
using Android.Content.PM;
using Android.Provider;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Updaters;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Client.Devices.Android;
using VpnHood.Core.Client.Devices.Android.Utils;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Net.Toolkit.Logging;
using AndroidUri = Android.Net.Uri;
using Uri = System.Uri;

namespace VpnHood.AppLogic.Stores.AndroidWeb;

/// <summary>
/// The update of an APK handed out outside the stores. Android's DownloadManager downloads the package
/// in its own process, so a minimized or killed app and a disconnect do not stop it, and a
/// PackageInstaller session installs it once the person confirms. Nothing starts unpressed: the notice
/// offers it, as the person may be on mobile data. The package lives in the app's external cache folder,
/// which no backup takes, named by its version, so what to remove needs no record of its own:
/// DownloadManager lists only this app's downloads. No option keeps a package after its install: it is of
/// no use then.
/// Not in the VPN service: it runs only while connected, Android lets it open no screen from the
/// background, and the install ends its process. DownloadManager takes the network of the app that asked,
/// and this app is always in the tunnel: a download goes direct before a connect, and on through the
/// tunnel after it, from where it was. The implementation rule that an updater runs apart from what it
/// updates cannot hold here, as Android lets no app run one: Android's process downloads and its installer
/// installs, only the press is the app's, and an app that no longer starts is updated from the website.
/// </summary>
public class AndroidWebAppUpdaterProvider : IAppUpdaterProvider
{
    private const string FolderName = "updates";
    private const string FilePrefix = "update-";
    private const string FileExtension = ".apk";
    private const string ApkMimeType = "application/vnd.android.package-archive";
    private const string InstallStatusAction = "VpnHood.AppLogic.Stores.AndroidWeb.INSTALL_STATUS";
    private const int NoSessionId = -1;

    private readonly Lock _lock = new();
    private readonly Lazy<bool> _isSupported = new(CalcIsSupported);
    private InstallStatusReceiver? _installStatusReceiver;
    private Version? _installingVersion;

    // The install session handed to Android's installer, and its version, until its last answer: a failure after the
    // person's confirmation is still this version's, where the version was forgotten at the confirmation
    private int _installSessionId = NoSessionId;
    private Version? _installSessionVersion;
    private Version? _failedVersion;
    private string? _failedMessage;

    private AndroidWebAppUpdaterProvider()
    {
    }

    /// <summary>
    /// The updater of the website's APK. Where this install may not take the package - a store installed
    /// the app and keeps it updated - it offers nothing, and the notice keeps the feed's link. It checks no
    /// key: Android itself refuses a package signed with another key than the installed app's.
    /// </summary>
    /// <returns>The updater.</returns>
    public static AndroidWebAppUpdaterProvider Create()
    {
        return new AndroidWebAppUpdaterProvider();
    }

    // Asked of Android at the first update check or the first newer release, never at the start, whose
    // state read has neither: the installer's checks are a few binder calls. DownloadManager's list waits
    // with it.
    private bool IsSupported => _isSupported.Value;

    /// <summary>
    /// The feed this install reads, as AppConfigs.GetUpdateInfoUrl names it: in an arm64 process the arm64
    /// APK's, a third the size, else the universal APK's. The process decides, not the build: the universal
    /// APK on an arm64 phone runs as arm64 too, so it moves to the arm64 APK at its next update. Every
    /// release publishes both feeds (pub/lib/Publish-GithubRelease.ps1); never name another.
    /// </summary>
    public static string FeedDistribution => RuntimeInformation.ProcessArchitecture == Architecture.Arm64
        ? "android-web-arm64"
        : "android-web";

    private static Context Context => Application.Context;

    // Android 8 and later let an app install apps only once the person allows it, in "Install unknown
    // apps"; a binder call, asked only while a downloaded package waits and at Install
    private static bool CanInstallPackages()
    {
        if (!OperatingSystem.IsAndroidVersionAtLeast(26))
            return true;

        var packageManager = Context.PackageManager ??
                             throw new InvalidOperationException("The app has no PackageManager.");
        return packageManager.CanRequestPackageInstalls();
    }

    private static DownloadManager DownloadManager =>
        Context.GetSystemService(Context.DownloadService) as DownloadManager ??
        throw new InvalidOperationException("This device has no DownloadManager.");

    // DownloadManager writes only to external storage, where Android's backups and transfers to a new
    // phone take the app's files folder but never its cache. Android may empty the cache when storage
    // runs low.
    private static string FolderPath => Path.Combine(
        Context.ExternalCacheDir?.AbsolutePath ??
        throw new InvalidOperationException("The app's external cache folder is not available."),
        FolderName);

    /// <inheritdoc/>
    /// <remarks>It is <see langword="false"/>: the app's notice offers the update.</remarks>
    public bool HasOwnScreen => false;

    /// <inheritdoc/>
    /// <remarks>
    /// It is <see langword="false"/>: the install is Android's package installer's, which stops the app itself.
    /// </remarks>
    public bool IsInstalling => false;

    /// <inheritdoc/>
    /// <remarks>
    /// It takes no network: it asks Android whether this install may update itself, then reads DownloadManager's list.
    /// An install a store keeps updated has no update here. It does not watch the cancellation token.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The device has no DownloadManager, the app has no package manager, or its external cache folder is not available.
    /// </exception>
    public Task<AppUpdateState> Check(AppRelease? feedRelease, IUiContext? uiContext,
        CancellationToken cancellationToken)
    {
        return Task.FromResult(IsSupported ? GetState(feedRelease) : AppUpdateState.None);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It reads Android's DownloadManager: another version's package is removed, and so is a failed download, whose
    /// reason the notice shows; a package gone from the cache folder is downloaded anew at the next Update.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The device has no DownloadManager, the app has no package manager, or its external cache folder is not available.
    /// </exception>
    public AppUpdateState GetState(AppRelease? feedRelease)
    {
        // no newer release and no update check yet: nothing to offer, and nothing to ask Android, as
        // what an install left is cleared by the first check
        if (feedRelease is null && !_isSupported.IsValueCreated)
            return AppUpdateState.None;

        if (!IsSupported)
            return AppUpdateState.None;

        var version = feedRelease?.Version;
        lock (_lock) {
            PackageDownload? current = null;
            foreach (var download in QueryDownloads()) {
                // another version's package, finished or not: only the latest version's is kept
                if (version is null || download.Version != version) {
                    Remove(download);
                    continue;
                }

                // a failed download goes at once; its reason stays for the notice, and Update starts anew
                if (download.Status == DownloadStatus.Failed) {
                    SetFailed(version, $"The download failed. {DescribeReason(download.Reason)}");
                    Remove(download);
                    continue;
                }

                // a package gone from the cache folder: Update downloads it anew
                if (download.Status == DownloadStatus.Successful && !File.Exists(download.FilePath)) {
                    SetFailed(version, "The downloaded file was removed.");
                    Remove(download);
                    continue;
                }

                current = download;
            }

            // the current download's file, or the one it is about to write
            DeleteOtherFiles(current is null ? null : current.FilePath ?? Path.Combine(FolderPath, FileNameOf(current.Version)));

            if (version is null)
                return AppUpdateState.None;

            if (current != null) {
                var stage = current.Status != DownloadStatus.Successful ? AppUpdateStage.Downloading
                    : version == _installingVersion ? AppUpdateStage.Installing
                    : AppUpdateStage.Downloaded;
                return new AppUpdateState {
                    Stage = stage,
                    DownloadedBytes = current.DownloadedBytes,
                    TotalBytes = current.TotalBytes > 0 ? current.TotalBytes : null,
                    // the notice says so before Install opens Android's page: a TV's lists every app that
                    // asked, so the person has to know which to turn on
                    IsInstallPermissionNeeded = stage == AppUpdateStage.Downloaded && !CanInstallPackages()
                };
            }

            return version == _failedVersion
                ? new AppUpdateState { Stage = AppUpdateStage.Failed, ErrorMessage = _failedMessage }
                : new AppUpdateState { Stage = AppUpdateStage.Available };
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Android's DownloadManager downloads the release's package, with its own notification, and the task completes once
    /// the download is queued; while one of the release is under way, or its install, it does nothing. A canceled call
    /// queues nothing; a queued download is DownloadManager's.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="feedRelease"/> is <see langword="null"/>, the device has no DownloadManager, the app has no package
    /// manager, or its external cache folder is not available.
    /// </exception>
    /// <exception cref="NotSupportedException">
    /// This install does not update itself, as a store keeps it updated, or the release's package is not on https; a
    /// debuggable build also takes http on the loopback, for a test feed.
    /// </exception>
    /// <exception cref="ArgumentNullException">The app has no package name or package manager.</exception>
    public Task StartUpdate(AppRelease? feedRelease, IUiContext? uiContext, CancellationToken cancellationToken)
    {
        var release = feedRelease ?? throw new InvalidOperationException("There is no newer version to download.");
        cancellationToken.ThrowIfCancellationRequested();
        EnsureSupported();
        if (!IsAllowedPackageUrl(release.PackageUrl))
            throw new NotSupportedException($"The package must come over https. PackageUrl: {release.PackageUrl}");

        lock (_lock) {
            // removes every other package, and this version's if it failed
            if (GetState(release).Stage is AppUpdateStage.Downloading or AppUpdateStage.Downloaded or
                AppUpdateStage.Installing)
                return Task.CompletedTask;

            _failedVersion = null;
            _failedMessage = null;

            // the feed's address, never the link it redirects to: GitHub's signed link lasts about 30
            // minutes, and after a longer cut DownloadManager asks the address again and goes on where it
            // stopped
            using var request = new DownloadManager.Request(AndroidUri.Parse(release.PackageUrl.AbsoluteUri));
            Directory.CreateDirectory(FolderPath);
            using var file = new Java.IO.File(FolderPath, FileNameOf(release.Version));
            request.SetDestinationUri(AndroidUri.FromFile(file));

            // Android's notification shows the progress while it runs, but not the end: a tap on it
            // would open the package outside the app, so the app tells the person itself
            request.SetNotificationVisibility(DownloadVisibility.Visible);
            request.SetTitle(AndroidUtils.GetAppName(Context));
            request.SetDescription(release.Version.ToString());
            request.SetMimeType(ApkMimeType);
            var id = DownloadManager.Enqueue(request);
            VhLogger.Instance.LogInformation("DownloadManager is downloading the update. Version: {Version}, Id: {Id}",
                release.Version, id);
        }

        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// Where Android must first let the app install apps ("Install unknown apps"), it opens that page and returns, and the
    /// person's next Install installs; otherwise it hands the package to Android's installer, whose own screen asks the
    /// person, and returns once the package is handed over. A canceled call starts nothing, and a cancel ends the copy of
    /// the package, or the install before Android's screen asks the person; one that installs is Android's.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// <paramref name="feedRelease"/> is <see langword="null"/>, its update is not downloaded, or a step of the install
    /// fails, as for an activity without a package manager.
    /// </exception>
    /// <exception cref="NotSupportedException">This install does not update itself, as a store keeps it updated.</exception>
    /// <exception cref="VpnHood.Core.Common.Exceptions.UiContextNotAvailableException">
    /// <paramref name="uiContext"/> is not an Android activity's UI context.
    /// </exception>
    public async Task CompleteUpdate(AppRelease? feedRelease, IUiContext? uiContext,
        CancellationToken cancellationToken)
    {
        var version = feedRelease?.Version ??
                      throw new InvalidOperationException("There is no newer version to install.");
        cancellationToken.ThrowIfCancellationRequested();
        EnsureSupported();
        var activity = (uiContext as AndroidUiContext ?? throw new UiContextNotAvailableException()).Activity;
        var packageManager = activity.PackageManager ??
                             throw new InvalidOperationException("The activity has no PackageManager.");
        var packageName = activity.PackageName ??
                          throw new InvalidOperationException("The activity has no package name.");

        // Android 8 and later ask the person once to let this app install apps; their next press installs.
        // Android 11 ends the app at the grant, and it comes back at Install: the download is DownloadManager's
        if (!CanInstallPackages()) {
            VhLogger.Instance.LogInformation("Asking the person to let the app install apps.");
            using var settingsIntent = new Intent(Settings.ActionManageUnknownAppSources,
                AndroidUri.Parse($"package:{packageName}"));
            activity.StartActivity(settingsIntent);
            return;
        }

        // before the mark below, which only the cleanup after it ends
        var packageInstaller = packageManager.PackageInstaller;

        string filePath;
        lock (_lock) {
            // a second press while the first one hands the package over
            var stage = GetState(feedRelease).Stage;
            if (stage == AppUpdateStage.Installing)
                return;

            if (stage != AppUpdateStage.Downloaded)
                throw new InvalidOperationException("The update has not been downloaded.");

            filePath = QueryDownloads().First(x => x.Version == version).FilePath ??
                       throw new InvalidOperationException("The update's file is not where it was downloaded.");
            _installingVersion = version;

            // An earlier session, its screen still up, is this press's to replace from here: its late answer, coming
            // while this one copies, cleared this mark and removed the package being copied
            _installSessionId = NoSessionId;
            _installSessionVersion = null;
        }

        // A session, not ACTION_VIEW on the file, which tells nothing back: the notice shows how the install
        // ended, a failure with its reason (ACTION_INSTALL_PACKAGE is deprecated too). From the mark above, every step
        // has the cleanup: a setup that failed outside it left the version Installing, refusing every later Install
        var sessionId = NoSessionId;
        try {
            EnsureInstallStatusReceiver();
            using var sessionParams = new PackageInstaller.SessionParams(PackageInstallMode.FullInstall);
            sessionParams.SetAppPackageName(packageName);
            sessionId = packageInstaller.CreateSession(sessionParams);
            using var session = packageInstaller.OpenSession(sessionId);
            await using (var input = File.OpenRead(filePath))
            await using (var output = session.OpenWrite("package", 0, input.Length)) {
                await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
                session.Fsync(output);
            }

            // not once the caller has given up: Android's screen would ask the person with no one waiting for it
            cancellationToken.ThrowIfCancellationRequested();

            // mutable: the installer writes its answer into it
            using var statusIntent = new Intent(InstallStatusAction).SetPackage(packageName);
            var pendingIntent = PendingIntent.GetBroadcast(activity, sessionId, statusIntent,
                                    PendingIntentFlags.UpdateCurrent | PendingIntentFlags.Mutable) ??
                                throw new InvalidOperationException("Could not create the install's status intent.");

            // named before the commit, whose answers may come at once
            lock (_lock) {
                _installSessionId = sessionId;
                _installSessionVersion = version;
            }

            session.Commit(pendingIntent.IntentSender);
            VhLogger.Instance.LogInformation("The update's install session is committed. Version: {Version}", version);
        }
        catch {
            lock (_lock) {
                _installingVersion = null;
                if (_installSessionId == sessionId) {
                    _installSessionId = NoSessionId;
                    _installSessionVersion = null;
                }
            }

            if (sessionId != NoSessionId)
                TryAbandonSession(packageInstaller, sessionId);

            throw;
        }
    }

    // An abandon that fails is logged: the caller has the install's own failure, and Android expires a session left
    // open
    private static void TryAbandonSession(PackageInstaller packageInstaller, int sessionId)
    {
        try {
            packageInstaller.AbandonSession(sessionId);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not abandon the update's install session. SessionId: {SessionId}",
                sessionId);
        }
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It gives <see langword="false"/>: this provider resumes no installer session.
    /// </remarks>
    public Task<bool> ResumeUpdate(IUiContext uiContext, CancellationToken cancellationToken)
    {
        return Task.FromResult(false);
    }

    /// <inheritdoc/>
    /// <remarks>It is <see langword="false"/>: the website's APK updates only from the notice.</remarks>
    public bool IsAutomaticUpdateSupported => false;

    /// <inheritdoc/>
    /// <remarks>It always throws <see cref="NotSupportedException"/>.</remarks>
    public Task<bool> IsAutomaticUpdateOn(CancellationToken cancellationToken)
    {
        throw new NotSupportedException("The website's APK updates only from the notice.");
    }

    /// <inheritdoc/>
    /// <remarks>It always throws <see cref="NotSupportedException"/>.</remarks>
    public Task SetAutomaticUpdate(bool isOn, CancellationToken cancellationToken)
    {
        throw new NotSupportedException("The website's APK updates only from the notice.");
    }

    internal void OnInstallStatus(Context context, Intent intent)
    {
        var status = (PackageInstallStatus)intent.GetIntExtra(PackageInstaller.ExtraStatus,
            (int)PackageInstallStatus.Failure);
        var message = intent.GetStringExtra(PackageInstaller.ExtraStatusMessage);
        var sessionId = intent.GetIntExtra(PackageInstaller.ExtraSessionId, NoSessionId);
        VhLogger.Instance.LogInformation(
            "The installer answered. Status: {Status}, Message: {Message}, SessionId: {SessionId}",
            status, message, sessionId);

        lock (_lock) {
            // an older session's late answer, after a newer Install, is no longer anyone's, nor one that names no
            // session, as another app may send before Android 13, where the receiver cannot be kept to the installer
            if (sessionId == NoSessionId || sessionId != _installSessionId)
                return;

            // Installing lasts only while the package is handed over: with Android's screen up the notice is
            // back at Install, so a screen that never answers leaves nothing stuck. The session's version stays
            // until its last answer, which may be a failure after the person confirmed
            var version = _installSessionVersion;
            _installingVersion = null;
            if (status != PackageInstallStatus.PendingUserAction) {
                _installSessionId = NoSessionId;
                _installSessionVersion = null;
            }

            switch (status) {
                // Android's own screen asks the person; the app is in front, since they just pressed
                case PackageInstallStatus.PendingUserAction:
                    StartConfirmation(context, intent);
                    break;

                // installed: this process ends with the app it replaced. Or the person said no: the
                // notice keeps Install
                case PackageInstallStatus.Success:
                case PackageInstallStatus.FailureAborted:
                    break;

                // a package Android refused it refuses again: Update downloads it anew
                default:
                    if (version != null) {
                        SetFailed(version, $"The install failed. {message ?? status.ToString()}");
                        foreach (var download in QueryDownloads().Where(x => x.Version == version))
                            Remove(download);
                    }

                    break;
            }
        }
    }

    // The installer's own confirmation screen, which the status names. Only a system app's: before
    // Android 13 the receiver cannot be kept from other apps, which must not get a screen of theirs
    // started from this app.
    private static void StartConfirmation(Context context, Intent intent)
    {
        var confirmIntent = OperatingSystem.IsAndroidVersionAtLeast(33)
            ? intent.GetParcelableExtra(Intent.ExtraIntent, Java.Lang.Class.FromType(typeof(Intent))) as Intent
            : intent.GetParcelableExtra(Intent.ExtraIntent) as Intent;

        var packageManager = context.PackageManager;
        var targetPackage = packageManager != null ? confirmIntent?.ResolveActivity(packageManager)?.PackageName : null;
        if (confirmIntent is null || targetPackage is null || !IsSystemApp(packageManager!, targetPackage)) {
            VhLogger.Instance.LogWarning("The installer's confirmation is not a system screen. Package: {Package}",
                targetPackage);
            return;
        }

        confirmIntent.AddFlags(ActivityFlags.NewTask);
        context.StartActivity(confirmIntent);
    }

    private void EnsureInstallStatusReceiver()
    {
        lock (_lock) {
            if (_installStatusReceiver != null)
                return;

            var receiver = new InstallStatusReceiver(this);
            using var filter = new IntentFilter(InstallStatusAction);
            if (OperatingSystem.IsAndroidVersionAtLeast(33))
                Context.RegisterReceiver(receiver, filter, ReceiverFlags.NotExported);
            else
                Context.RegisterReceiver(receiver, filter);

            _installStatusReceiver = receiver;
        }
    }

    // the notice offers no Update or Install here, so only a caller of the API gets this far
    private void EnsureSupported()
    {
        if (!IsSupported)
            throw new NotSupportedException(
                "This install does not update itself: a store keeps it updated.");
    }

    private void SetFailed(Version version, string message)
    {
        VhLogger.Instance.LogWarning("The update failed. Version: {Version}, Message: {Message}", version, message);
        _failedVersion = version;
        _failedMessage = message;
    }

    // https only, as the package replaces the app. The app's Debug build, which Android marks
    // debuggable, also takes a loopback http address: the emulator's test feed, reached through adb
    // reverse. Not #if DEBUG: that is this library's build, Release in every app that takes it from NuGet.
    private static bool IsAllowedPackageUrl(Uri packageUrl)
    {
        if (packageUrl.Scheme == Uri.UriSchemeHttp && packageUrl.IsLoopback &&
            Context.ApplicationInfo?.Flags.HasFlag(ApplicationInfoFlags.Debuggable) == true)
            return true;

        return packageUrl.Scheme == Uri.UriSchemeHttps;
    }

    private static string FileNameOf(Version version) => FilePrefix + version + FileExtension;

    private static void Remove(PackageDownload download)
    {
        VhLogger.Instance.LogDebug("Removing an update's package. Version: {Version}, Id: {Id}",
            download.Version, download.Id);
        DownloadManager.Remove(download.Id);
    }

    // A package file no download names: one DownloadManager has forgotten (the person cleared its list),
    // or one it renamed beside an older file. Only this provider's names; DownloadManager's own
    // temporary files are left to it.
    private static void DeleteOtherFiles(string? keepFilePath)
    {
        var folder = new DirectoryInfo(FolderPath);
        if (!folder.Exists)
            return;

        foreach (var file in folder.GetFiles(FilePrefix + "*" + FileExtension)) {
            if (file.FullName == keepFilePath)
                continue;

            VhLogger.Instance.LogDebug("Deleting a leftover update file. File: {File}", file.Name);
            file.Delete();
        }
    }

    private static List<PackageDownload> QueryDownloads()
    {
        var downloads = new List<PackageDownload>();
        var folderPath = FolderPath;
        using var query = new DownloadManager.Query();
        using var cursor = DownloadManager.InvokeQuery(query);
        if (cursor is null)
            return downloads;

        var idIndex = cursor.GetColumnIndexOrThrow(DownloadManager.ColumnId);
        var descriptionIndex = cursor.GetColumnIndexOrThrow(DownloadManager.ColumnDescription);
        var localUriIndex = cursor.GetColumnIndexOrThrow(DownloadManager.ColumnLocalUri);
        var statusIndex = cursor.GetColumnIndexOrThrow(DownloadManager.ColumnStatus);
        var reasonIndex = cursor.GetColumnIndexOrThrow(DownloadManager.ColumnReason);
        var downloadedIndex = cursor.GetColumnIndexOrThrow(DownloadManager.ColumnBytesDownloadedSoFar);
        var totalIndex = cursor.GetColumnIndexOrThrow(DownloadManager.ColumnTotalSizeBytes);
        while (cursor.MoveToNext()) {
            // DownloadManager lists only this app's downloads, and this app downloads nothing else
            // through it. The description holds the version: it is there from the start, while the
            // file's path comes only once DownloadManager writes, so a download that waits, or failed
            // before it wrote, would otherwise go unseen
            if (!Version.TryParse(cursor.GetString(descriptionIndex), out var version))
                continue;

            var localUri = cursor.GetString(localUriIndex);
            var filePath = localUri is null ? null : AndroidUri.Parse(localUri)?.Path;
            downloads.Add(new PackageDownload {
                Id = cursor.GetLong(idIndex),
                Version = version,
                FilePath = filePath is not null && Path.GetDirectoryName(filePath) == folderPath ? filePath : null,
                Status = (DownloadStatus)cursor.GetInt(statusIndex),
                Reason = cursor.GetInt(reasonIndex),
                DownloadedBytes = cursor.GetLong(downloadedIndex),
                TotalBytes = cursor.GetLong(totalIndex)
            });
        }

        return downloads;
    }

    private static string DescribeReason(int reason)
    {
        return reason switch {
            < 1000 => $"The server answered HTTP {reason}.",
            (int)DownloadError.InsufficientSpace => "There is not enough storage.",
            (int)DownloadError.DeviceNotFound => "No storage was found.",
            (int)DownloadError.CannotResume => "It could not be resumed.",
            (int)DownloadError.HttpDataError => "The connection was lost.",
            (int)DownloadError.TooManyRedirects => "The server redirected too many times.",
            (int)DownloadError.FileError => "The file could not be written.",
            _ => $"Error {reason}."
        };
    }

    // An install may take the package unless a store installed it; then the feed's link stays.
    private static bool CalcIsSupported()
    {
        try {
            var packageManager = Context.PackageManager ??
                                 throw new InvalidOperationException("The app has no PackageManager.");
            var packageName = Context.PackageName ??
                              throw new InvalidOperationException("The app has no package name.");

            // a store that installed the app keeps it updated, and a store's rules may forbid an app
            // that updates itself (IzzyOnDroid's do, unless the person opts in)
            var installer = GetInstallerPackageName(packageManager, packageName);
            if (installer != null && installer != packageName && !IsPhoneInstaller(packageManager, installer)) {
                VhLogger.Instance.LogInformation(
                    "A store installed the app and keeps it updated; it does not update itself. Installer: {Installer}",
                    installer);
                return false;
            }

            return true;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not tell whether the app may update itself.");
            return false;
        }
    }

    private static string? GetInstallerPackageName(PackageManager packageManager, string packageName)
    {
        if (OperatingSystem.IsAndroidVersionAtLeast(30))
            return packageManager.GetInstallSourceInfo(packageName).InstallingPackageName;

        return packageManager.GetInstallerPackageName(packageName);
    }

    // The phone's own package installer, whatever its name on that brand: the one that answers Android's
    // install intent, or a system app named for it where the intent resolves to a chooser.
    private static bool IsPhoneInstaller(PackageManager packageManager, string installer)
    {
        // ACTION_INSTALL_PACKAGE is deprecated with nothing in its place, and stays the installer's own
        using var intent = new Intent(Intent.ActionInstallPackage)
            .SetDataAndType(AndroidUri.Parse("content://update/update.apk"), ApkMimeType);
        var resolved = packageManager.ResolveActivity(intent, (PackageInfoFlags)0)?.ActivityInfo?.PackageName;
        return installer == resolved ||
               (installer.Contains("packageinstaller", StringComparison.OrdinalIgnoreCase) &&
                IsSystemApp(packageManager, installer));
    }

    private static bool IsSystemApp(PackageManager packageManager, string packageName)
    {
        var flags = packageManager.GetApplicationInfo(packageName, (PackageInfoFlags)0).Flags;
        return flags.HasFlag(ApplicationInfoFlags.System);
    }
}
