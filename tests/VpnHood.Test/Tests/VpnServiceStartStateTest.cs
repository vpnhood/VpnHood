using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Manager;

namespace VpnHood.Test.Tests;

// The ask a start that failed before its service's first word leaves open: which words of a service count for it, until
// when, and how long it stays open
[TestClass]
public class VpnServiceStartStateTest : TestBase
{
    private static readonly TimeSpan LateLimit = TimeSpan.FromMinutes(2);

    // A word counts for the ask where its service made it no earlier than the ask less the processes' clock margin, 2
    // seconds, and while the look is no later than the ask plus the late limit. A tick outside either counts for
    // nothing, and so does a word with no time, the manager's own; a look past the limit closes the ask
    [TestMethod]
    public async Task A_word_counts_for_an_ask_from_its_clock_margin_until_its_late_limit()
    {
        var startState = new VpnServiceStartState(CreateStatus());
        var askedTime = await AskAndFail(startState);
        Assert.AreEqual<DateTime?>(askedTime, startState.ServiceAskedTime);

        var clockMargin = TimeSpan.FromSeconds(2);
        var tick = TimeSpan.FromTicks(1);
        Assert.AreEqual<DateTime?>(askedTime,
            startState.FindServiceAsk(CreateWord(askedTime - clockMargin), askedTime, LateLimit));

        Assert.IsNull(startState.FindServiceAsk(CreateWord(askedTime - clockMargin - tick), askedTime, LateLimit),
            "A word made before the ask's clock margin counted for it.");

        Assert.IsNull(startState.FindServiceAsk(CreateWord(createdTime: null), askedTime, LateLimit),
            "The manager's own word counted for the ask.");

        Assert.AreEqual<DateTime?>(askedTime,
            startState.FindServiceAsk(CreateWord(askedTime), askedTime + LateLimit, LateLimit));

        Assert.IsNull(startState.FindServiceAsk(CreateWord(askedTime), askedTime + LateLimit + tick, LateLimit),
            "A word looked at past the late limit counted for the ask.");

        Assert.IsNull(startState.ServiceAskedTime, "An ask past its late limit stayed open.");
    }

    // An ask stays open, the one a queued stop of its service checks for, until a newer failed start's ask replaces it, or
    // a start owns the state, whose service is its own
    [TestMethod]
    public async Task An_ask_stays_open_until_a_newer_ask_or_a_start_under_way()
    {
        var startState = new VpnServiceStartState(CreateStatus());
        var olderAskedTime = await AskAndFail(startState);
        Assert.IsTrue(startState.IsServiceAskOpen(olderAskedTime));

        // a newer start's ask, made a second later at least by the cached clock, replaces it
        await Task.Delay(TimeSpan.FromSeconds(2), TestCt);
        var newerAskedTime = await AskAndFail(startState);
        Assert.IsFalse(startState.IsServiceAskOpen(olderAskedTime), "An older ask stayed open beside a newer one.");
        Assert.IsTrue(startState.IsServiceAskOpen(newerAskedTime));

        // a start under way owns the state, and its service's words
        await using var scope = await startState.Begin(TestCt);
        Assert.IsFalse(startState.IsServiceAskOpen(newerAskedTime), "An ask stayed open beside a start under way.");
        Assert.IsNull(startState.FindServiceAsk(CreateWord(newerAskedTime), newerAskedTime, LateLimit),
            "A word of a start under way counted for an older ask.");
    }

    // The late limit decides an ask's first sighting of its service up only: the claim it makes, whose caller arranges
    // the service's one stop, keeps the ask past the limit. A start that begins drops the claim, as the start's service
    // is its own: the older ask it leaves closes at its limit again
    [TestMethod]
    public async Task A_claimed_ask_outlives_its_late_limit_until_a_start_begins()
    {
        var startState = new VpnServiceStartState(CreateStatus());
        var askedTime = await AskAndFail(startState);
        var pastLimit = askedTime + LateLimit + TimeSpan.FromTicks(1);
        Assert.IsTrue(startState.ClaimServiceAsk(askedTime));
        Assert.IsFalse(startState.ClaimServiceAsk(askedTime), "A second sighting arranged a second stop.");
        Assert.AreEqual<DateTime?>(askedTime, startState.FindServiceAsk(CreateWord(askedTime), pastLimit, LateLimit),
            "A claimed ask closed at its late limit.");

        await FailBeforeAsk(startState);
        Assert.AreEqual<DateTime?>(askedTime, startState.ServiceAskedTime,
            "A start that asked nothing closed an older ask.");

        Assert.IsNull(startState.FindServiceAsk(CreateWord(askedTime), pastLimit, LateLimit),
            "A start's begin left the older ask claimed.");

        Assert.IsNull(startState.ServiceAskedTime, "An ask past its late limit stayed open.");
    }

    // A sighting during a stop is that stop's: it arranges no other, its claim keeps the ask past its late limit, and
    // the stop's end closes the ask. A stop that took none closes none, and a sighting after it arranges a stop of its
    // own
    [TestMethod]
    public async Task A_claim_made_during_a_stop_is_that_stops_until_it_ends()
    {
        var startState = new VpnServiceStartState(CreateStatus());
        var askedTime = await AskAndFail(startState);
        var pastLimit = askedTime + LateLimit + TimeSpan.FromTicks(1);

        startState.BeginStop();
        Assert.IsFalse(startState.ClaimServiceAsk(askedTime), "A sighting during a stop arranged a stop of its own.");
        Assert.AreEqual<DateTime?>(askedTime, startState.FindServiceAsk(CreateWord(askedTime), pastLimit, LateLimit),
            "The ask a stop took closed at its late limit.");

        Assert.IsTrue(startState.EndStop(), "The stop's end left the ask it took open.");
        Assert.IsNull(startState.ServiceAskedTime);

        var nextAskedTime = await AskAndFail(startState);
        startState.BeginStop();
        Assert.IsFalse(startState.EndStop(), "A stop closed an ask it did not take.");
        Assert.AreEqual<DateTime?>(nextAskedTime, startState.ServiceAskedTime);
        Assert.IsTrue(startState.ClaimServiceAsk(nextAskedTime));
    }

    // a start that asked the device for the service and failed before its service's first word, which leaves its ask
    private async Task<DateTime> AskAndFail(VpnServiceStartState startState)
    {
        await using var scope = await startState.Begin(TestCt);
        scope.MarkServiceAsked();
        scope.Fail(new TimeoutException("The service gave no word."));
        return scope.ServiceAskedTime ?? throw new InvalidOperationException("The start asked nothing.");
    }

    // a start that failed before it asked the device for the service
    private async Task FailBeforeAsk(VpnServiceStartState startState)
    {
        await using var scope = await startState.Begin(TestCt);
        scope.Fail(new UnauthorizedAccessException("The person refused the VPN."));
    }

    // the status of a VPN service of the test's own
    private VpnServiceStatus CreateStatus()
    {
        var configFolder = Path.Combine(TestHelper.WorkingPath, "VpnService");
        Directory.CreateDirectory(configFolder);
        return new VpnServiceStatus(configFolder);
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
