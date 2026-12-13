using System.Text.Json;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Exceptions;
using VpnHood.Core.Client.VpnServices.Host;
using VpnHood.Core.Client.VpnServices.Host.Sessions;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Filtering.Abstractions;
using VpnHood.Core.Proxies.Management.Abstractions;
using VpnHood.Core.Proxies.Management.Abstractions.Options;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.VpnAdapters.Abstractions;
using VpnHood.Test.Device;
using VpnHood.Test.Providers;

namespace VpnHood.Test.Tests;

[TestClass]
public class VpnServiceHostTest : TestBase
{
    // A session's end counted as written before its write, so one whose write failed, as where the file was held,
    // barred the next, and the status file never showed the end. The next is written. A file held open refuses its
    // replace on Windows alone; a folder in its place refuses it everywhere
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task A_failed_write_of_a_sessions_end_leaves_the_next_to_be_written(bool isHeldOpen)
    {
        if (isHeldOpen)
            AssertReplaceOfHeldFileRefused();

        var context = new VpnServiceContext(CreateFolder());
        var sessionId = context.BeginSession();

        if (isHeldOpen) {
            await using (new FileStream(context.StatusFilePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
                Assert.IsFalse(await context.TryWriteConnectionInfo(sessionId, CreateEnd(), TestCt));
        }
        else {
            Directory.CreateDirectory(context.StatusFilePath);
            Assert.IsFalse(await context.TryWriteConnectionInfo(sessionId, CreateEnd(), TestCt));
            Directory.Delete(context.StatusFilePath);
        }

        Assert.IsTrue(await context.TryWriteConnectionInfo(sessionId, CreateEnd(), TestCt));
        var written = JsonSerializer.Deserialize<ConnectionInfo>(
            await File.ReadAllTextAsync(context.StatusFilePath, TestCt));

        Assert.AreEqual(ClientState.Disposed, written?.ClientState);
    }

    // The service's write took no writers' lock, so the app's look and write, a failed start's end, could put out the
    // service's word. Its write waits while another writer holds the lock, and is made once it lets go
    [TestMethod]
    public async Task The_services_write_waits_for_the_writers_lock()
    {
        var folder = CreateFolder();
        var context = new VpnServiceContext(folder);
        var sessionId = context.BeginSession();
        var write = await WriteWhileLockHeld(context, sessionId, folder);
        Assert.IsTrue(await write.WaitAsync(TimeSpan.FromSeconds(10), TestCt),
            "The write failed once the lock was free.");

        var written = JsonSerializer.Deserialize<ConnectionInfo>(
            await File.ReadAllTextAsync(context.StatusFilePath, TestCt));

        Assert.AreEqual(ClientState.Disposed, written?.ClientState);
    }

    // a write of the session's end begun while another writer holds the lock, which nothing may land beside
    private async Task<Task<bool>> WriteWhileLockHeld(VpnServiceContext context, int sessionId, string folder)
    {
        using var statusLock = await VpnServiceStatusFile.LockAsync(folder, TestCt);
        var write = context.TryWriteConnectionInfo(sessionId, CreateEnd(), TestCt);
        await Task.Delay(300, TestCt);
        Assert.IsFalse(write.IsCompleted, "The write did not wait for the writers' lock.");
        Assert.IsFalse(File.Exists(context.StatusFilePath), "The write landed beside the lock's holder.");
        return write;
    }

    // Windows refuses the replace of a file held open, which another system takes as it is
    private static void AssertReplaceOfHeldFileRefused()
    {
        if (!OperatingSystem.IsWindows())
            Assert.Inconclusive("Windows only: a file held open refuses its replace there.");
    }

    // A session whose end could not be written was open to any word after it, so a Connected the client had sent
    // before its end replaced it, in the state the app reads and then on disk. The end stands; only it is written again
    [TestMethod]
    public async Task A_session_whose_end_could_not_be_written_takes_no_older_word()
    {
        AssertReplaceOfHeldFileRefused();
        var context = new VpnServiceContext(CreateFolder());
        var sessionId = context.BeginSession();

        await using (new FileStream(context.StatusFilePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None)) {
            Assert.IsFalse(await context.TryWriteConnectionInfo(sessionId, CreateEnd(), TestCt));
            Assert.IsFalse(await context.TryWriteConnectionInfo(sessionId, CreateInfo(ClientState.Connected), TestCt));
            Assert.AreEqual(ClientState.Disposed, context.ConnectionInfo.ClientState);
        }

        Assert.IsFalse(await context.TryWriteConnectionInfo(sessionId, CreateInfo(ClientState.Connected), TestCt));
        Assert.IsTrue(await context.TryWriteConnectionInfo(sessionId, CreateEnd(), TestCt));
        var written = JsonSerializer.Deserialize<ConnectionInfo>(
            await File.ReadAllTextAsync(context.StatusFilePath, TestCt));

        Assert.AreEqual(ClientState.Disposed, written?.ClientState);
    }

    // An answer to the app between a new session's begin and its first word told the last session's word, its end say,
    // as this one's: a stop asked then took it for the end at once. A session with no word yet reads as initializing
    [TestMethod]
    public async Task A_session_with_no_word_yet_reads_as_initializing()
    {
        var context = new VpnServiceContext(CreateFolder());
        var sessionId = context.BeginSession();
        Assert.IsTrue(await context.TryWriteConnectionInfo(sessionId, CreateEnd(), TestCt));

        context.BeginSession();
        Assert.AreEqual(ClientState.Initializing, context.ConnectionInfo.ClientState);
    }

    // A session's end whose write failed was replaced by a later end of the session, so a stop's reason, a revoke's say,
    // was lost where an end with none came next and was written, by itself or by an answer's retry. The first end
    // stands, and is the one written again
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public async Task A_sessions_first_end_stands_through_its_later_ends(bool isRetriedByAnswer)
    {
        AssertReplaceOfHeldFileRefused();
        var context = new VpnServiceContext(CreateFolder());
        var sessionId = context.BeginSession();

        await using (new FileStream(context.StatusFilePath, FileMode.Create, FileAccess.ReadWrite, FileShare.None)) {
            Assert.IsFalse(await context.TryWriteConnectionInfo(sessionId,
                CreateInfo(ClientState.Disposed, new VpnServiceRevokedException()), TestCt));

            Assert.IsFalse(await context.TryWriteConnectionInfo(sessionId, CreateEnd(), TestCt));
        }

        Assert.IsTrue(isRetriedByAnswer
            ? await context.TryRewriteEnd(sessionId, TestCt)
            : await context.TryWriteConnectionInfo(sessionId, CreateEnd(), TestCt));

        var written = JsonSerializer.Deserialize<ConnectionInfo>(
            await File.ReadAllTextAsync(context.StatusFilePath, TestCt));

        Assert.AreEqual(ClientState.Disposed, written?.ClientState);
        Assert.IsTrue(written?.Error?.Is<VpnServiceRevokedException>(), "The first end's reason was lost.");
    }

    // A proxies' reset kept from before the session was lost where the next reconfigure came once the session was up,
    // or where applying the kept one failed. The next one carries it, the rest of its own as it came
    [TestMethod]
    public void A_kept_reconfigures_proxies_reset_goes_on_with_the_next()
    {
        var nextParams = ClientReconfigurer.WithKeptReset(CreateReconfigureParams(resetStates: true),
            CreateReconfigureParams(resetStates: false, proxyMode: ProxyMode.Simple));

        Assert.IsTrue(nextParams.ProxyOptions.ResetStates);
        Assert.AreEqual(ProxyMode.Simple, nextParams.ProxyOptions.Mode);

        // none kept, or one with no reset: the next one is as it came
        Assert.IsFalse(ClientReconfigurer.WithKeptReset(null, CreateReconfigureParams(resetStates: false))
            .ProxyOptions.ResetStates);

        Assert.IsFalse(ClientReconfigurer.WithKeptReset(CreateReconfigureParams(resetStates: false),
            CreateReconfigureParams(resetStates: false)).ProxyOptions.ResetStates);
    }

    private static ClientReconfigureParams CreateReconfigureParams(bool resetStates,
        ProxyMode proxyMode = ProxyMode.Managed)
    {
        return new ClientReconfigureParams {
            DropQuic = false,
            DropUdp = false,
            UseTcpForwarding = false,
            AllowAnonymousTracker = false,
            ChannelProtocol = ChannelProtocol.Tcp,
            UnroutedIpMode = SplitUnsupportedIpMode.Block,
            UnsupportedIpV6Mode = SplitUnsupportedIpMode.Block,
            UseKillSwitch = false,
            ProxyOptions = new ProxyOptions { Mode = proxyMode, ResetStates = resetStates }
        };
    }

    // A derived factory's mapper that failed left the domain filter open, which holds its split database
    [TestMethod]
    public async Task A_filter_whose_mapper_fails_closes_its_domain_filter()
    {
        var domainFilter = new DisposalRecordingDomainFilter();
        using var vpnAdapter = new TestNullVpnAdapter();
        var folder = CreateFolder();

        await Assert.ThrowsExactlyAsync<InvalidOperationException>(() => VpnServiceClientBuilder.BuildNetFilter(
            new FailingMapperClientFactory(domainFilter),
            new VpnHoodClientParams {
                ServiceOptions = new VpnServiceOptions {
                    ClientOptions = new ClientOptions { AdapterName = "test", AccessKey = "test", ClientId = "test" }
                },
                VpnAdapter = vpnAdapter,
                SocketFactory = new TestSocketFactory(),
                ConfigFolder = folder,
                DataFolder = folder
            }, TestCt));

        Assert.IsTrue(domainFilter.IsDisposed);
    }

    // A stop's reason was the host's, not its session's: a session that ends as a newer one begins and is stopped read
    // the newer one's reason, and its end told of it for a moment. It is the session's own
    [TestMethod]
    public void A_newer_sessions_stop_reason_is_not_an_older_ones()
    {
        var context = new VpnServiceContext(CreateFolder());
        var connectState = new VpnServiceConnectState(context, new UnusedHandler(), (_, _) => { });
        var olderSessionId = connectState.Admit(forceReconnect: true, endedSessionId: null).Connect?.SessionId ??
                             throw new InvalidOperationException("The first connect was not admitted.");
        var newerSessionId = connectState.Admit(forceReconnect: true, endedSessionId: null).Connect?.SessionId ??
                             throw new InvalidOperationException("The second connect was not admitted.");

        connectState.MarkDisconnectRequested(new VpnServiceRevokedException());
        Assert.IsNull(connectState.GetDisconnectException(olderSessionId), "The older session read the newer one's stop.");
        Assert.IsTrue(connectState.GetDisconnectException(newerSessionId) is VpnServiceRevokedException);
    }

    // The status was written in place, emptied first, so a reader in between met no word or a cut one, which the app
    // took for no service: it is replaced whole, and a reader meets one whole word or the next, never a part. The
    // writes begin once the reader has read the first word, and it meets the second too
    [TestMethod]
    public async Task A_reader_never_meets_the_status_half_written()
    {
        var context = new VpnServiceContext(CreateFolder());
        var sessionId = context.BeginSession();
        ConnectionInfo[] words = [CreateLongWord('a'), CreateLongWord('b')];
        Assert.IsTrue(await context.TryWriteConnectionInfo(sessionId, words[0], TestCt));

        using var writesCts = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var firstRead = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reader = Task.Run(() => ReadWords(context.StatusFilePath, firstRead, writesCts.Token), TestCt);
        await firstRead.Task.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
        try {
            for (var i = 1; i <= 300; i++)
                Assert.IsTrue(await context.TryWriteConnectionInfo(sessionId, words[i % 2], TestCt));
        }
        finally {
            await writesCts.CancelAsync();
        }

        Assert.AreEqual(2, (await reader).Count, "The reader met no word after its first.");
    }

    // The names of the whole words a reader met, looking again and again a moment apart, as the app's refresh does far
    // less often, until the token ends its looks; a cut word fails its read
    private async Task<IReadOnlyCollection<string>> ReadWords(string statusFilePath, TaskCompletionSource firstRead,
        CancellationToken cancellationToken)
    {
        var sessionNames = new HashSet<string>();
        while (!cancellationToken.IsCancellationRequested) {
            try {
                await using var stream = new FileStream(statusFilePath, FileMode.Open, FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete);

                var word = await JsonSerializer.DeserializeAsync<ConnectionInfo>(stream, cancellationToken: TestCt) ??
                           throw new InvalidOperationException("The status file holds no word.");

                sessionNames.Add(word.SessionName ?? throw new InvalidOperationException("The word has no name."));
                firstRead.TrySetResult();
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or FileNotFoundException) {
                // a replace under way on Windows, which a reader may meet as the moment the name moves
            }

            await Task.Delay(1, TestCt);
        }

        return sessionNames;
    }

    // a word long enough that a write in place takes its time, named by the letter given
    private static ConnectionInfo CreateLongWord(char letter)
    {
        return new ConnectionInfo {
            ClientState = ClientState.Connected,
            CreatedTime = DateTime.UtcNow,
            ClientStateChangedTime = null,
            ClientStateProgress = null,
            ProxyConnectorStatus = null,
            SessionInfo = null,
            SessionStatus = null,
            SessionName = new string(letter, 64 * 1024),
            Error = null
        };
    }

    private string CreateFolder()
    {
        var folder = Path.Combine(TestHelper.WorkingPath, nameof(VpnServiceHostTest) + "_" + Guid.CreateVersion7());
        Directory.CreateDirectory(folder);
        return folder;
    }

    private static ConnectionInfo CreateEnd()
    {
        return CreateInfo(ClientState.Disposed);
    }

    private static ConnectionInfo CreateInfo(ClientState clientState, Exception? error = null)
    {
        return new ConnectionInfo {
            ClientState = clientState,
            CreatedTime = DateTime.UtcNow,
            ClientStateChangedTime = null,
            ClientStateProgress = null,
            ProxyConnectorStatus = null,
            SessionInfo = null,
            SessionStatus = null,
            Error = error?.ToApiError()
        };
    }

    private sealed class FailingMapperClientFactory(IDomainFilter domainFilter) : VpnHoodClientFactory
    {
        protected override IDomainFilter CreateInnerDomainFilter(VpnHoodClientParams clientParams) => domainFilter;

        public override IIpMapper CreateIpMapper(VpnHoodClientParams clientParams) =>
            throw new InvalidOperationException("The mapper failed.");
    }

    // a platform of which nothing is used here
    private sealed class UnusedHandler : IVpnServiceHandler
    {
        public bool CanReconnect => true;

        public IVpnAdapter CreateAdapter(VpnAdapterSettings adapterSettings) =>
            throw new NotSupportedException();

        public VpnHoodClientFactory CreateClientFactory() => throw new NotSupportedException();
        public void ShowNotification(ConnectionInfo connectionInfo, CancellationToken cancellationToken) { }
        public void StopNotification() { }
        public void StopSelf() { }
    }

    // a filter that only tells whether it was closed
    private sealed class DisposalRecordingDomainFilter : IDomainFilter
    {
        public bool IsDisposed { get; private set; }
        public bool IsEmpty => true;
        public event EventHandler? Changed { add { } remove { } }
        public FilterAction Process(string? domainName) => FilterAction.Default;
        public Task Reconfigure(CancellationToken cancellationToken) => Task.CompletedTask;
        public void Dispose() => IsDisposed = true;
    }
}
