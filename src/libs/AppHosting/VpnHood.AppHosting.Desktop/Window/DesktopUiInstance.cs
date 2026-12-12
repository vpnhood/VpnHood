using System.Diagnostics;
using System.IO.Pipes;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.App;
using VpnHood.AppHosting.Desktop.Abstractions;
using VpnHood.AppHosting.Desktop.Platform;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppHosting.Desktop.Window;

// One window per app, person and session: the open window serves a named pipe of its own app's, person's
// and session's - .NET's pipes are Unix sockets on Linux, so this one piece serves both desktops - and a
// second launch there asks it to come forward and ends. Another person, the same one in another session
// (the console and Remote Desktop), or another app - a Debug build beside a release - finds no pipe of
// theirs and gets a window of its own.
//
// A launch looks for the window and, finding none, serves the name, both under a lock of the
// session, so of two launches at once - the sign-in entry's and a person's click - one opens the
// window and the other finds it. The pipe is asked before it is served, since on Linux a second
// server would take the name over rather than fail, and the open window always has the next
// listener waiting, so the name never goes unanswered between two launches.
//
// A launch given an access key - a file opened with the app - hands it to the open window, whose UI
// imports it, before bringing it forward: in the Store edition the app is in that window's process,
// and nothing else could reach it. A Quick Launch - the Store edition's entry of its own - has the
// open window connect, the same way.
internal sealed class DesktopUiInstance : IAsyncDisposable
{
    private const string ShowCommand = "show";
    private const string ImportAccessKeyCommand = "import-access-key"; // the key on the next line
    private const string QuickLaunchCommand = "quick-launch";
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromMilliseconds(500);
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(10);
    private static readonly TimeSpan LockRetryDelay = TimeSpan.FromMilliseconds(50);
    private const PipeOptions Options = PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly;

    // A sandboxed app may serve a pipe only in its own namespace, which Windows keeps to the app and the session; kept to
    // the current user too, the pipe's DACL leaves the app's package out, and a second launch could not open it.
    private const string SandboxedPipePrefix = @"LOCAL\";
    private const PipeOptions SandboxedOptions = PipeOptions.Asynchronous;

    private readonly string _pipeName;
    private readonly PipeOptions _pipeOptions;
    private readonly IDesktopUi _ui;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly Task _serving;
    private readonly AsyncLock _disposeLock = new();
    private bool _disposed;

    private DesktopUiInstance(string pipeName, PipeOptions pipeOptions, IDesktopUi ui)
    {
        _pipeName = pipeName;
        _pipeOptions = pipeOptions;
        _ui = ui;
        _serving = Serve(CreateServer(), _cancellation.Token);
    }

    // This launch's window, the UI a later launch brings forward, or null when this person already
    // has one open in this session, which has been asked to come forward and been handed the access
    // key, if this launch has one, or asked to connect, if it is a Quick Launch. The lock is let go only
    // once this launch's server holds the name.
    public static async Task<DesktopUiInstance?> TryClaim(IDesktopUiPaths paths, IDesktopSession desktopSession,
        IDesktopUi ui, string? accessKey, bool isQuickLaunch, CancellationToken cancellationToken)
    {
        var name = BuildName(paths.AppId, desktopSession.Name);
        await using var sessionLock = await TakeSessionLock(paths.UiDataPath, name, cancellationToken).Vhc();
        var (pipeName, pipeOptions) = desktopSession.IsSandboxed
            ? (SandboxedPipePrefix + name, SandboxedOptions)
            : (name, Options);

        var isExistingShown = await TryShowExisting(pipeName, pipeOptions, desktopSession, accessKey, isQuickLaunch,
            cancellationToken).Vhc();

        return isExistingShown ? null : new DesktopUiInstance(pipeName, pipeOptions, ui);
    }

    // One name per app, person and session, in characters every platform's pipe and file names take: the app by its
    // id, which no other app on the machine has, where two apps' executables may share a name.
    private static string BuildName(string appId, string sessionName)
    {
        var name = sessionName.Length > 0
            ? $"{appId}-ui-{Environment.UserName}-{sessionName}"
            : $"{appId}-ui-{Environment.UserName}";
        return new string(name.Select(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray());
    }

    // A file of the person's held with no sharing: an exclusive flock on Linux, a share lock on
    // Windows, which the system lets go of with the process, so a launch that dies holding it leaves
    // nothing behind. Another launch holds it for half a second at most, while it looks for the window.
    private static async Task<FileStream> TakeSessionLock(string folderPath, string name,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(folderPath);
        var options = new FileStreamOptions {
            Mode = FileMode.OpenOrCreate,
            Access = FileAccess.ReadWrite,
            Share = FileShare.None
        };

        if (!OperatingSystem.IsWindows())
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;

        var path = Path.Combine(folderPath, $"{name}.lock");
        var stopwatch = Stopwatch.StartNew();
        while (true) {
            try {
                return new FileStream(path, options);
            }
            catch (IOException ex) when (InstanceLockFile.IsHeld(ex) && stopwatch.Elapsed < LockTimeout) {
                await Task.Delay(LockRetryDelay, cancellationToken).Vhc();
            }
        }
    }

    private static async Task<bool> TryShowExisting(string pipeName, PipeOptions pipeOptions,
        IDesktopSession desktopSession, string? accessKey, bool isQuickLaunch, CancellationToken cancellationToken)
    {
        await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.Out, pipeOptions);
        try {
            await client.ConnectAsync(ConnectTimeout, cancellationToken).Vhc();
        }
        catch (Exception ex) when (ex is TimeoutException or IOException) {
            return false; // nobody serves it: this launch is the window
        }

        // before the command, on which the window comes forward
        desktopSession.HandForegroundTo(client);

        // a key is one line: vh: and its base64
        await using var writer = new StreamWriter(client);
        if (accessKey != null) {
            await writer.WriteLineAsync(ImportAccessKeyCommand.AsMemory(), cancellationToken).Vhc();
            await writer.WriteLineAsync(accessKey.AsMemory(), cancellationToken).Vhc();
        }
        else if (isQuickLaunch) {
            await writer.WriteLineAsync(QuickLaunchCommand.AsMemory(), cancellationToken).Vhc();
        }
        else {
            await writer.WriteLineAsync(ShowCommand.AsMemory(), cancellationToken).Vhc();
        }

        await writer.FlushAsync(cancellationToken).Vhc();
        return true;
    }

    private NamedPipeServerStream CreateServer()
    {
        return new NamedPipeServerStream(_pipeName, PipeDirection.In,
            NamedPipeServerStream.MaxAllowedServerInstances, PipeTransmissionMode.Byte, _pipeOptions);
    }

    private async Task Serve(NamedPipeServerStream server, CancellationToken cancellationToken)
    {
        try {
            while (true) {
                await server.WaitForConnectionAsync(cancellationToken).Vhc();
                var connected = server;
                server = CreateServer();
                _ = Answer(connected, cancellationToken);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            // the window is gone
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "The window stopped listening for a second launch.");
        }
        finally {
            await server.DisposeAsync().Vhc();
        }
    }

    // What a second launch asks: this window, to the front, importing the key it was given or connecting for a Quick
    // Launch. The window first, while the foreground is still the launch's to give: the UI may take the key or the
    // connect in its turn, after the launches before it.
    private async Task Answer(NamedPipeServerStream connected, CancellationToken cancellationToken)
    {
        await using var pipe = connected;
        try {
            using var reader = new StreamReader(pipe);
            var command = await reader.ReadLineAsync(cancellationToken).Vhc();
            if (command == ImportAccessKeyCommand &&
                await reader.ReadLineAsync(cancellationToken).Vhc() is { } accessKey) {
                var import = _ui.ImportAccessKey(accessKey, cancellationToken);
                await _ui.BringToFront(cancellationToken).Vhc();
                await import.Vhc();
            }
            else if (command == QuickLaunchCommand) {
                var quickLaunch = _ui.QuickLaunch(cancellationToken);
                await _ui.BringToFront(cancellationToken).Vhc();
                await quickLaunch.Vhc();
            }
            else if (command == ShowCommand) {
                await _ui.BringToFront(cancellationToken).Vhc();
            }
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested) {
            VhLogger.Instance.LogWarning(ex, "Could not bring the window forward for a second launch.");
        }
    }

    public async ValueTask DisposeAsync()
    {
        // a second close waits for the first one's end
        using var scopeLock = await _disposeLock.LockAsync(CancellationToken.None).Vhc();
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        await _cancellation.CancelAsync().Vhc();
        await _serving.Vhc();
        _cancellation.Dispose();
    }
}
