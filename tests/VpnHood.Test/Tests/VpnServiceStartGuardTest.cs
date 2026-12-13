using System.Text.Json;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Manager;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Test.Device;

namespace VpnHood.Test.Tests;

// The ask a start that failed before its service's first word leaves open: which words of a service count for it, until
// when, and how long it stays open
[TestClass]
public class VpnServiceStartGuardTest : TestBase
{
    private static readonly TimeSpan LateLimit = TimeSpan.FromMinutes(2);

    // A word counts for the ask where its service made it no earlier than the ask less the processes' clock margin, 2
    // seconds, and while the look is no later than the ask plus the late limit. A tick outside either counts for
    // nothing, and so does a word with no time, the manager's own; a look past the limit closes the ask
    [TestMethod]
    public async Task A_word_counts_for_an_ask_from_its_clock_margin_until_its_late_limit()
    {
        var startGuard = new VpnServiceStartGuard(CreateStateStore());
        var askedTime = await AskAndFail(startGuard);
        Assert.AreEqual(askedTime, startGuard.ServiceAskedTime);

        var clockMargin = TimeSpan.FromSeconds(2);
        var tick = TimeSpan.FromTicks(1);
        Assert.AreEqual(askedTime,
            startGuard.FindServiceAsk(CreateWord(askedTime - clockMargin), askedTime, LateLimit));

        Assert.IsNull(startGuard.FindServiceAsk(CreateWord(askedTime - clockMargin - tick), askedTime, LateLimit),
            "A word made before the ask's clock margin counted for it.");

        Assert.IsNull(startGuard.FindServiceAsk(CreateWord(createdTime: null), askedTime, LateLimit),
            "The manager's own word counted for the ask.");

        Assert.AreEqual(askedTime,
            startGuard.FindServiceAsk(CreateWord(askedTime), askedTime + LateLimit, LateLimit));

        Assert.IsNull(startGuard.FindServiceAsk(CreateWord(askedTime), askedTime + LateLimit + tick, LateLimit),
            "A word looked at past the late limit counted for the ask.");

        Assert.IsNull(startGuard.ServiceAskedTime, "An ask past its late limit stayed open.");
    }

    // An ask stays open, the one a queued stop of its service checks for, until a newer failed start's ask replaces it, or
    // a start owns the state, whose service is its own
    [TestMethod]
    public async Task An_ask_stays_open_until_a_newer_ask_or_a_start_under_way()
    {
        var startGuard = new VpnServiceStartGuard(CreateStateStore());
        var olderAskedTime = await AskAndFail(startGuard);
        Assert.IsTrue(startGuard.IsServiceAskOpen(olderAskedTime));

        // a newer start's ask, made a second later at least by the cached clock, replaces it
        await Task.Delay(TimeSpan.FromSeconds(2), TestCt);
        var newerAskedTime = await AskAndFail(startGuard);
        Assert.IsFalse(startGuard.IsServiceAskOpen(olderAskedTime), "An older ask stayed open beside a newer one.");
        Assert.IsTrue(startGuard.IsServiceAskOpen(newerAskedTime));

        // a start under way owns the state, and its service's words
        await using var scope = await startGuard.Begin(TestCt);
        Assert.IsFalse(startGuard.IsServiceAskOpen(newerAskedTime), "An ask stayed open beside a start under way.");
        Assert.IsNull(startGuard.FindServiceAsk(CreateWord(newerAskedTime), newerAskedTime, LateLimit),
            "A word of a start under way counted for an older ask.");
    }

    // The late limit decides an ask's first sighting of its service up only: the claim it makes, whose caller arranges
    // the service's one stop, keeps the ask past the limit. A start that begins drops the claim, as the start's service
    // is its own: the older ask it leaves closes at its limit again
    [TestMethod]
    public async Task A_claimed_ask_outlives_its_late_limit_until_a_start_begins()
    {
        var startGuard = new VpnServiceStartGuard(CreateStateStore());
        var askedTime = await AskAndFail(startGuard);
        var pastLimit = askedTime + LateLimit + TimeSpan.FromTicks(1);
        Assert.IsTrue(startGuard.ClaimServiceAsk(askedTime));
        Assert.IsFalse(startGuard.ClaimServiceAsk(askedTime), "A second sighting arranged a second stop.");
        Assert.AreEqual(askedTime, startGuard.FindServiceAsk(CreateWord(askedTime), pastLimit, LateLimit),
            "A claimed ask closed at its late limit.");

        await FailBeforeAsk(startGuard);
        Assert.AreEqual(askedTime, startGuard.ServiceAskedTime,
            "A start that asked nothing closed an older ask.");

        Assert.IsNull(startGuard.FindServiceAsk(CreateWord(askedTime), pastLimit, LateLimit),
            "A start's begin left the older ask claimed.");

        Assert.IsNull(startGuard.ServiceAskedTime, "An ask past its late limit stayed open.");
    }

    // A sighting during a stop is that stop's: it arranges no other, its claim keeps the ask past its late limit, and
    // the stop's end closes the ask. A stop that took none closes none, and a sighting after it arranges a stop of its
    // own
    [TestMethod]
    public async Task A_claim_made_during_a_stop_is_that_stops_until_it_ends()
    {
        var startGuard = new VpnServiceStartGuard(CreateStateStore());
        var askedTime = await AskAndFail(startGuard);
        var pastLimit = askedTime + LateLimit + TimeSpan.FromTicks(1);

        startGuard.BeginStop();
        Assert.IsFalse(startGuard.ClaimServiceAsk(askedTime), "A sighting during a stop arranged a stop of its own.");
        Assert.AreEqual(askedTime, startGuard.FindServiceAsk(CreateWord(askedTime), pastLimit, LateLimit),
            "The ask a stop took closed at its late limit.");

        Assert.IsTrue(startGuard.EndStop(), "The stop's end left the ask it took open.");
        Assert.IsNull(startGuard.ServiceAskedTime);

        var nextAskedTime = await AskAndFail(startGuard);
        startGuard.BeginStop();
        Assert.IsFalse(startGuard.EndStop(), "A stop closed an ask it did not take.");
        Assert.AreEqual(nextAskedTime, startGuard.ServiceAskedTime);
        Assert.IsTrue(startGuard.ClaimServiceAsk(nextAskedTime));
    }

    // a start that asked the device for the service and failed before its service's first word, which leaves its ask
    private async Task<DateTime> AskAndFail(VpnServiceStartGuard startGuard)
    {
        await using var scope = await startGuard.Begin(TestCt);
        scope.MarkServiceAsked();
        scope.Fail(new TimeoutException("The service gave no word."));
        return scope.ServiceAskedTime ?? throw new InvalidOperationException("The start asked nothing.");
    }

    // The writers' lock on the status file is one holder's at a time, the next taking it once the first lets it go
    [TestMethod]
    public async Task The_status_writers_lock_has_one_holder_at_a_time()
    {
        var configFolder = CreateConfigFolder();
        var first = await VpnServiceStatusFile.LockAsync(configFolder, TestCt);
        var second = VpnServiceStatusFile.LockAsync(configFolder, TestCt);
        await Task.Delay(300, TestCt);
        Assert.IsFalse(second.IsCompleted, "A second writer took the lock beside the first.");

        first.Dispose();
        (await second.WaitAsync(TimeSpan.FromSeconds(5), TestCt)).Dispose();
    }

    // A failed start's own end, written where the file still held the start's Initializing, put out the service's
    // first word when that came between its look and its write: a stop then waited for a word that was gone, and the
    // service connected after the person's disconnect. The look and the write are one step under the writers' lock: an
    // end that waits for the lock looks once it has it, and leaves the word the service wrote before
    [TestMethod]
    public async Task A_failed_starts_end_never_puts_out_the_services_first_word()
    {
        var configFolder = CreateConfigFolder();
        var stateStore = new VpnServiceStateStore(configFolder);
        var statusFilePath = Path.Combine(configFolder, ClientOptions.VpnStatusFileName);
        await stateStore.SetInitializing();

        // the end waits while another writer holds the lock, which writes the service's first word meanwhile
        var end = await EndWhileServiceWrites(stateStore, configFolder, statusFilePath);
        Assert.IsFalse(await end.WaitAsync(TimeSpan.FromSeconds(10), TestCt),
            "The start's end took the file for its own.");

        var fileWord = await TestVpnServiceWords.Read(statusFilePath, TestCt);
        Assert.IsNotNull(fileWord.CreatedTime, "The start's end put out the service's word.");
    }

    // a failed start's end begun while the service holds the writers' lock and writes its first word
    private async Task<Task<bool>> EndWhileServiceWrites(VpnServiceStateStore stateStore, string configFolder,
        string statusFilePath)
    {
        using var statusLock = await VpnServiceStatusFile.LockAsync(configFolder, TestCt);
        var end = stateStore.TryEndInitializing(new TimeoutException("No word."));
        await Task.Delay(300, TestCt);
        Assert.IsFalse(end.IsCompleted, "The start's end did not wait for the writers' lock.");
        await FileUtils.WriteAllTextAtomicAsync(statusFilePath,
            JsonSerializer.Serialize(TestVpnServiceWords.Create(ClientState.Initializing)), TestCt);

        return end;
    }

    // a config folder of the test's own
    private string CreateConfigFolder()
    {
        var configFolder = Path.Combine(TestHelper.WorkingPath, "VpnService_" + Guid.CreateVersion7());
        Directory.CreateDirectory(configFolder);
        return configFolder;
    }

    // a start that failed before it asked the device for the service
    private async Task FailBeforeAsk(VpnServiceStartGuard startGuard)
    {
        await using var scope = await startGuard.Begin(TestCt);
        scope.Fail(new UnauthorizedAccessException("The person refused the VPN."));
    }

    // the state store of a VPN service of the test's own
    private VpnServiceStateStore CreateStateStore()
    {
        var configFolder = Path.Combine(TestHelper.WorkingPath, "VpnService");
        Directory.CreateDirectory(configFolder);
        return new VpnServiceStateStore(configFolder);
    }

    // a service's word made at the time given; with none, the manager's own
    private static ConnectionInfo CreateWord(DateTime? createdTime)
    {
        return new ConnectionInfo {
            ClientState = ClientState.Connected,
            CreatedTime = createdTime,
            ClientStateChangedTime = null,
            ClientStateProgress = null,
            ProxyConnectorStatus = null,
            SessionInfo = null,
            SessionStatus = null,
            Error = null
        };
    }
}
