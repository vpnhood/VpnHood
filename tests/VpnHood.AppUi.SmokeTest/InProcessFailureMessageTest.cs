using System.IO;
using System.IO.Pipes;
using System.Net;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using VpnHood.AppHosting.Desktop;
using VpnHood.AppHosting.Desktop.Abstractions;
using VpnHood.AppHosting.Desktop.Platform;

namespace VpnHood.AppUi.SmokeTest;

// The in-process host's failure, as the Store edition's window has it (InProcessDesktopHost): where the UI's own
// message failed too, as after a UI start that failed half way, which Avalonia cannot set up again, the person saw
// nothing, and the run ended with 1. Windows' own box now shows the run's failure. It opens a real message box, so it
// needs a desktop.
[TestClass]
[TestCategory(UiPageWalkTest.Category)]
public class InProcessFailureMessageTest
{
    private const string StartFailure = "The test's app could not start.";
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(30);
    public required TestContext TestContext { get; set; }
    private CancellationToken TestCt => TestContext.CancellationToken;

    [TestMethod]
    public async Task A_failure_whose_message_fails_too_shows_in_windows_own_box()
    {
        if (!Environment.UserInteractive)
            Assert.Inconclusive("The box needs an interactive desktop.");

        var initParams = new DesktopInitParams {
            AppId = $"VpnHoodTest-{Guid.NewGuid():N}",
            AppName = "VpnHood Test",
            AppVersion = new Version(1, 0),
            AppOptionsFactory = _ => throw new NotSupportedException("The test starts no app."),
            Ui = new FailingMessageUi(),
            IsAddAccessKeySupported = true
        };

        var mainThreadId = new TaskCompletionSource<uint>(TaskCreationOptions.RunContinuationsAsynchronously);
        var exitCode = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var mainThread = new Thread(() => {
            mainThreadId.SetResult(ThreadMessageBoxes.CurrentThreadId);
            exitCode.SetResult(InProcessDesktopHost.Run([], initParams, new FailingStartPlatform(initParams.AppId)));
        });
        mainThread.SetApartmentState(ApartmentState.STA);
        mainThread.IsBackground = true; // a failed test's box keeps no test host up
        mainThread.Start();

        var threadId = await mainThreadId.Task.WaitAsync(Wait, TestCt);
        try {
            ThreadMessageBoxes.Close(await ThreadMessageBoxes.WaitFor(threadId, StartFailure, Wait, TestCt));
            Assert.AreEqual(1, await exitCode.Task.WaitAsync(Wait, TestCt));
        }
        finally {
            ThreadMessageBoxes.CloseAll(threadId);
        }
    }

    // A UI whose one message fails, as after a start that failed half way.
    private sealed class FailingMessageUi : IDesktopUi
    {
        public void Run(DesktopUiParams uiParams, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public void RunMessage(DesktopUiMessageParams messageParams, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("The UI's message could not show either.");

        public Task BringToFront(CancellationToken cancellationToken) => Task.CompletedTask;
        public Task ImportAccessKey(string accessKey, CancellationToken cancellationToken) => Task.CompletedTask;
        public Task QuickLaunch(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    // A platform whose app cannot start.
    private sealed class FailingStartPlatform(string appId)
        : IInProcessDesktopPlatform, IDesktopUiPaths, IDesktopSession, ILoopbackPeerCheck
    {
        public IDesktopUiPaths Paths => this;
        public ILoopbackPeerCheck PeerCheck => this;
        public IDesktopSession DesktopSession => this;
        public bool UseTray => false;
        public IDesktopShell? Shell => null;
        public string AppId => appId;
        public string InstanceName => appId;
        public string UiDataPath => Path.Combine(Path.GetTempPath(), appId);
        public string Name => "";
        public bool IsSandboxed => false;

        public ILoggerProvider CreateLoggerProvider() => NullLoggerProvider.Instance;
        public IAppDaemonHost CreateApp() => throw new InvalidOperationException(StartFailure);
        public void HandForegroundTo(NamedPipeClientStream window) => throw new NotSupportedException();

        public Task<bool> IsOwnedBy(IPEndPoint local, IPEndPoint remote, int processId,
            CancellationToken cancellationToken) => throw new NotSupportedException();
    }
}
