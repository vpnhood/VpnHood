using VpnHood.Core.Client.VpnServices.Host.Android;

namespace VpnHood.Test.Tests;

// When the Android VPN service stops itself (VpnServiceStops, compiled here from the Android project), against a fake of
// Android's own rule: a stop that names a start stops the service only where that start is the latest Android has
// counted, and Android counts a start as it is asked for, before the service's work for it runs.
[TestClass]
public class VpnServiceStopsTest
{
    private sealed class FakeAndroid
    {
        public int CountedStartId { get; set; }
        public int? StoppedBy { get; private set; }

        public void StopSelf(int startId)
        {
            if (startId == -1 || startId == CountedStartId)
                StoppedBy = startId;
        }
    }

    // a connect start: Android counts it, then the service's work hands it to the host
    private static void Connect(FakeAndroid android, VpnServiceStops stops, int startId)
    {
        android.CountedStartId = startId;
        stops.BeginConnect(startId);
    }

    // a session up on start 1, with its adapter open
    private static object ConnectFirst(FakeAndroid android, VpnServiceStops stops)
    {
        var adapter = new object();
        Connect(android, stops, 1);
        stops.AddAdapter(adapter);
        stops.EndConnect();
        return adapter;
    }

    // An older session's ask, whose look came before a newer connect reached the host, named the newer start and
    // stopped the service under it: a quick reconnect dropped by itself (399). It waits for that connect, which came up
    [TestMethod]
    public void An_older_sessions_late_ask_leaves_a_connect_on_its_way_up()
    {
        var android = new FakeAndroid();
        var stops = new VpnServiceStops(android.StopSelf);
        stops.RemoveAdapter(ConnectFirst(android, stops));

        // the old session's ask comes as the new start's connect is on its way
        Connect(android, stops, 2);
        stops.Ask();
        Assert.IsNull(android.StoppedBy, "The older session's ask stopped the newer connect.");

        var newAdapter = new object();
        stops.AddAdapter(newAdapter);
        stops.EndConnect();
        Assert.IsNull(android.StoppedBy, "The ask that waited stopped the session that came up.");

        // the new session's own end stops the service
        stops.RemoveAdapter(newAdapter);
        stops.Ask();
        Assert.AreEqual(2, android.StoppedBy);
    }

    // The same ask held past the newer connect's end, its session up: the open adapter is that session's, and the ask
    // leaves it, nor does a later start that is no connect carry the ask out, though Android counted that start first
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void An_older_sessions_ask_after_a_newer_session_is_up_leaves_it(bool isLaterStartCounted)
    {
        var android = new FakeAndroid();
        var stops = new VpnServiceStops(android.StopSelf);
        stops.RemoveAdapter(ConnectFirst(android, stops));
        Connect(android, stops, 2);
        stops.AddAdapter(new object());
        stops.EndConnect();

        if (isLaterStartCounted)
            android.CountedStartId = 3;

        stops.Ask();
        android.CountedStartId = 3;
        Assert.IsNull(android.StoppedBy, "The older session's ask stopped the newer session.");
        Assert.IsTrue(stops.TryBeginOther(3), "A later start took the newer session for nothing running.");
        Assert.IsNull(android.StoppedBy, "A later start stopped the newer session.");
    }

    // An older session's ask in the host's own reconnect, between its adapters, that Android kept the service for, as
    // it had counted a start since, left the service idle, and that start's work then stopped the session the
    // reconnect brought up. The reconnect's adapter is something running again
    [TestMethod]
    public void A_session_up_again_by_the_hosts_reconnect_is_not_stopped_by_a_later_start()
    {
        var android = new FakeAndroid();
        var stops = new VpnServiceStops(android.StopSelf);
        stops.RemoveAdapter(ConnectFirst(android, stops));
        android.CountedStartId = 3;
        stops.Ask();
        Assert.IsNull(android.StoppedBy);

        stops.AddAdapter(new object());
        Assert.IsTrue(stops.TryBeginOther(3), "The start took the reconnected session for nothing running.");
        Assert.IsNull(android.StoppedBy);
    }

    // a connect that failed asks before its connect is over: the ask goes at its end, as it left nothing up
    [TestMethod]
    public void A_failed_connects_own_ask_stops_the_service_at_its_end()
    {
        var android = new FakeAndroid();
        var stops = new VpnServiceStops(android.StopSelf);
        Connect(android, stops, 1);
        var adapter = new object();
        stops.AddAdapter(adapter);
        stops.RemoveAdapter(adapter);
        stops.Ask();
        Assert.IsNull(android.StoppedBy, "The service stopped before its connect was over.");

        stops.EndConnect();
        Assert.AreEqual(1, android.StoppedBy);
    }

    // A start Android counted just before a session's last ask, whose work had not run, made Android keep the service,
    // and its work did not stop it, which ran on with nothing in it (400). Its work stops the service
    [TestMethod]
    public void A_start_whose_count_made_android_keep_the_service_stops_it()
    {
        var android = new FakeAndroid();
        var stops = new VpnServiceStops(android.StopSelf);
        stops.RemoveAdapter(ConnectFirst(android, stops));

        android.CountedStartId = 2; // an unknown action, or the notification's Disconnect, its work not yet run
        stops.Ask();
        Assert.IsNull(android.StoppedBy, "Android stopped the service for an older start.");

        Assert.IsFalse(stops.TryBeginOther(2), "The start found something running.");
        Assert.AreEqual(2, android.StoppedBy);
    }

    // a binding keeps the service after a stop Android took: a start that is no connect then finds nothing running
    [TestMethod]
    public void A_start_after_a_stop_a_binding_outlived_stops_the_service_again()
    {
        var android = new FakeAndroid();
        var stops = new VpnServiceStops(android.StopSelf);
        stops.RemoveAdapter(ConnectFirst(android, stops));
        stops.Ask();
        Assert.AreEqual(1, android.StoppedBy);

        android.CountedStartId = 2;
        Assert.IsFalse(stops.TryBeginOther(2), "The start found something running.");
        Assert.AreEqual(2, android.StoppedBy);
    }

    // a start that is no connect while a session is up leaves it, and the session's end stops with that start
    [TestMethod]
    public void A_start_that_is_no_connect_leaves_a_session_up()
    {
        var android = new FakeAndroid();
        var stops = new VpnServiceStops(android.StopSelf);
        var adapter = ConnectFirst(android, stops);

        android.CountedStartId = 2;
        Assert.IsTrue(stops.TryBeginOther(2));
        Assert.IsNull(android.StoppedBy);

        stops.RemoveAdapter(adapter);
        stops.Ask();
        Assert.AreEqual(2, android.StoppedBy);
    }

    // The first fix for 400, a remembered ask that the next start carried out, stopped a live session: an older
    // session's late ask, then a newer connect up, then a third start. Nothing of the late ask stays
    [TestMethod]
    public void An_older_sessions_late_ask_is_not_carried_out_by_a_later_start()
    {
        var android = new FakeAndroid();
        var stops = new VpnServiceStops(android.StopSelf);
        stops.RemoveAdapter(ConnectFirst(android, stops));

        Connect(android, stops, 2);
        stops.Ask();
        stops.AddAdapter(new object());
        stops.EndConnect();

        android.CountedStartId = 3;
        Assert.IsTrue(stops.TryBeginOther(3), "A later start took the live session for nothing running.");
        Assert.IsNull(android.StoppedBy);
    }

    // a connect start after a stop Android kept the service for: its own end stops the service, not a later start
    [TestMethod]
    public void A_connect_start_takes_over_a_kept_service()
    {
        var android = new FakeAndroid();
        var stops = new VpnServiceStops(android.StopSelf);
        stops.RemoveAdapter(ConnectFirst(android, stops));
        android.CountedStartId = 2;
        stops.Ask();
        Assert.IsNull(android.StoppedBy);

        stops.BeginConnect(2);
        stops.AddAdapter(new object());
        stops.EndConnect();
        android.CountedStartId = 3;
        Assert.IsTrue(stops.TryBeginOther(3), "A start after the connect stopped its session.");
        Assert.IsNull(android.StoppedBy);
    }

    // A connect start whose work failed before it reached the host stopped the service with its own id outside the
    // count, so a start counted after it found nothing to stop it. It stops where nothing runs, and leaves a session up
    [TestMethod]
    public void A_start_that_failed_before_the_host_stops_only_where_nothing_runs()
    {
        var android = new FakeAndroid();
        var stops = new VpnServiceStops(android.StopSelf);
        var adapter = ConnectFirst(android, stops);

        android.CountedStartId = 2;
        stops.Abandon(2);
        Assert.IsNull(android.StoppedBy, "The failed start stopped the session up.");

        stops.RemoveAdapter(adapter);
        android.CountedStartId = 3;
        stops.Abandon(3);
        Assert.AreEqual(3, android.StoppedBy);
    }
}
