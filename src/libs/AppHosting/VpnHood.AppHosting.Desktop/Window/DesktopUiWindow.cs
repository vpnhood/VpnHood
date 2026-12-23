using Microsoft.Extensions.Logging;
using VpnHood.AppHosting.Desktop.Abstractions;
using VpnHood.AppHosting.Desktop.Platform;
using VpnHood.Net.Toolkit.Assets;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppHosting.Desktop.Window;

// The window and the one message shown in its place, for both of the window's hosts: the service's
// window (UiCommand) and the app's own process (InProcessDesktopHost).
internal static class DesktopUiWindow
{
    // The key a launch was given, out of its file; or null once the person has been told why the file
    // could not be read, or that the head takes no keys, in the UI's one message - in the window's place,
    // or beside the open one.
    internal static async Task<string?> TryReadAccessKey(IDesktopUiPaths paths, DesktopInitParams initParams,
        MainThreadQueue mainThread, string accessKeyInput, CancellationToken cancellationToken)
    {
        try {
            return AccessKeyInput.ReadForLaunch(accessKeyInput, initParams.IsAddAccessKeySupported);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or NotSupportedException) {
            VhLogger.Instance.LogError(ex, "Could not take the access key the app was opened with.");
            await RunMessage(paths, initParams, mainThread, DesktopUiMessageKind.Failure, ex.Message,
                cancellationToken).Vhc();
            return null;
        }
    }

    // The UI's one message in the window's place, on the host's main thread as the window would run, until the person
    // closes it. Where the UI's fails too, as after a UI start that failed half way, which Avalonia cannot set up
    // again, Windows' own box shows the text, as it loads nothing of the UI: the person reads why the app could not
    // run, not why its message could not show. Only the host's own cancel ends it unshown.
    internal static async Task RunMessage(IDesktopUiPaths paths, DesktopInitParams initParams,
        MainThreadQueue mainThread, DesktopUiMessageKind kind, string text, CancellationToken cancellationToken)
    {
        try {
            await mainThread.Run(() => initParams.Ui.RunMessage(new DesktopUiMessageParams {
                Kind = kind,
                AppName = initParams.AppName,
                Text = text,
                UiAssetProvider = CreateUiAssets(paths, initParams)
            }, cancellationToken)).Vhc();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not show the UI's message, so Windows' own box shows its text.");
            await mainThread.Run(() => WindowsFailureMessage.Show(initParams.AppName, text)).Vhc();
        }
    }

    // The UI over a connection to the app, until it ends: the service's app, or the one this process
    // holds itself (InProcessDesktopHost). It ends by itself - its window closed, its tray's Exit - or
    // with the command: a signal, a logout; or once the service answers as a newer version - an update
    // replaced it under the open window - which this returns true for. The UI imports the access key
    // the launch was given, if any, and connects for a Quick Launch.
    internal static async Task<bool> RunWindow(IDesktopUiPaths paths, DesktopInitParams initParams,
        MainThreadQueue mainThread, DaemonConnection connection, bool useTray, bool keepRunningWhileConnected,
        IDesktopShell? shell, bool startHidden, string? accessKey, bool isQuickLaunch, CancellationToken cancellationToken)
    {
        using var serviceNewer = new CancellationTokenSource();
        using var uiCancellation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, serviceNewer.Token);
        // a handler under way may outlive the using: the window is over then, and TryCancel takes a disposed source
        // ReSharper disable once AccessToDisposedClosure
        void OnNewerServiceAnswered(object? sender, EventArgs e) => serviceNewer.TryCancel();
        connection.NewerServiceAnswered += OnNewerServiceAnswered;

        // on the host's main thread, which a window needs; this waits until the UI ends
        var uiParams = new DesktopUiParams {
            Api = connection.Api,
            UiAssetProvider = CreateUiAssets(paths, initParams),
            ApiUrlProvider = connection.ApiUrlProvider,
            UiDataPath = paths.UiDataPath,
            StartHidden = startHidden,
            UseTray = useTray,
            KeepRunningWhileConnected = keepRunningWhileConnected,
            Shell = shell,
            AccessKey = accessKey,
            IsQuickLaunch = isQuickLaunch
        };
        try {
            // ReSharper disable once AccessToDisposedClosure
            await mainThread.Run(() => initParams.Ui.Run(uiParams, uiCancellation.Token)).Vhc();
        }
        catch (OperationCanceledException) when (serviceNewer.IsCancellationRequested &&
                                                 !cancellationToken.IsCancellationRequested) {
            // the newer service's, as the run was starting: it ends as the window's own end does, and starts again
        }
        finally {
            connection.NewerServiceAnswered -= OnNewerServiceAnswered;
        }

        return serviceNewer.IsCancellationRequested && !cancellationToken.IsCancellationRequested;
    }

    // The UI's own copy of the content, under this user's cache: the daemon extracted its own under
    // its storage, which a session may not write.
    internal static IAssetProvider CreateUiAssets(IDesktopUiPaths paths, DesktopInitParams initParams)
    {
        var packagedAssetProvider = new FolderAssetProvider(AppContext.BaseDirectory);
        var zips = initParams.UiZipAssetPaths
            .Select(x => new Asset(packagedAssetProvider, x))
            .ToArray();

        return CompositeAssetProvider.FromZips(zips, paths.UiContentCachePath);
    }
}
