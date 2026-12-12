using VpnHood.AppLogic.Stores.GooglePlay.Billing;

namespace VpnHood.AppLogic.Test.Tests;

// Play billing's connection, whose native half needs Play: a connect Play never answers kept its client, and every
// later request joined that connect and timed out, until the app was restarted.
[TestClass]
public class BillingConnectionTest : TestAppBase
{
    // a deadline short enough for a test, with wide room on both sides of it
    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(1);

    private sealed class TestClient
    {
        public TaskCompletionSource NextConnect { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Connected { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsReady { get; set; }
        public bool IsRetired { get; set; }
        public int ConnectCount { get; set; }
    }

    private sealed class TestClientSource : IBillingClientSource<TestClient>
    {
        public List<TestClient> Clients { get; } = [];

        public TestClient Create()
        {
            var client = new TestClient();
            Clients.Add(client);
            return client;
        }

        public bool IsReady(TestClient client) => client.IsReady;

        // the connect's answer as Play gives it, and a signal once it is taken in, late or not
        public async Task Connect(TestClient client)
        {
            client.ConnectCount++;
            await client.NextConnect.Task;
            client.IsReady = true;
            client.Connected.TrySetResult();
        }

        public void Retire(TestClient client) => client.IsRetired = true;
    }

    // The test's own watchdog: a request left hanging fails the test, never passing for the connect's own timeout
    private static async Task<T> Watch<T>(Task<T> task)
    {
        if (await Task.WhenAny(task, Task.Delay(TimeSpan.FromSeconds(10))) != task)
            Assert.Fail("The request was left hanging.");

        return await task;
    }

    // A connect Play never answers ends at its own deadline for everyone who joined it, retires its client, and the
    // next request makes a new one; the retired client's late answer readies nothing of the new one's
    [TestMethod]
    public async Task A_connect_that_never_answers_gives_the_next_request_a_new_client()
    {
        var clientSource = new TestClientSource();
        using var connection = new BillingConnection<TestClient>(clientSource, ConnectTimeout);

        // two callers join the connect; a third gives up its wait, which ends the connect for nobody
        var firstRequest = connection.GetReadyClient(TestCt);
        var secondRequest = connection.GetReadyClient(TestCt);
        using var thirdCancellationTokenSource = CancellationTokenSource.CreateLinkedTokenSource(TestCt);
        var thirdRequest = connection.GetReadyClient(thirdCancellationTokenSource.Token);
        await thirdCancellationTokenSource.CancelAsync();
        await Assert.ThrowsAsync<OperationCanceledException>(() => Watch(thirdRequest));

        await Assert.ThrowsExactlyAsync<TimeoutException>(() => Watch(firstRequest));
        await Assert.ThrowsExactlyAsync<TimeoutException>(() => Watch(secondRequest));
        Assert.IsTrue(clientSource.Clients[0].IsRetired);

        var nextRequest = connection.GetReadyClient(TestCt);
        Assert.HasCount(2, clientSource.Clients);
        clientSource.Clients[1].NextConnect.SetResult();
        Assert.AreSame(clientSource.Clients[1], await Watch(nextRequest));

        // the retired client's late answer, taken in whole
        clientSource.Clients[0].NextConnect.SetResult();
        await clientSource.Clients[0].Connected.Task.WaitAsync(TestCt);
        Assert.AreSame(clientSource.Clients[1], await Watch(connection.GetReadyClient(TestCt)));
        Assert.HasCount(2, clientSource.Clients);
    }

    // A client with a payment under way keeps the payment's answer, so a connect of its that missed its deadline
    // retired nothing, and the next request after the payment joined a second connect on it, which Play answers with
    // an error at once, so the client stayed: the retirement put off is done as the payment ends
    [TestMethod]
    public async Task A_client_with_a_payment_under_way_is_retired_once_the_payment_ends()
    {
        var clientSource = new TestClientSource();
        using var connection = new BillingConnection<TestClient>(clientSource, ConnectTimeout);
        var readyRequest = connection.GetReadyClient(TestCt);
        clientSource.Clients[0].NextConnect.SetResult();
        var client = await Watch(readyRequest);

        // the client loses its connection while its payment's sheet is up, and Play never answers its connect again
        var paymentScope = connection.BeginPayment(client);
        client.IsReady = false;
        client.NextConnect = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Assert.ThrowsExactlyAsync<TimeoutException>(() => Watch(connection.GetReadyClient(TestCt)));
        Assert.IsFalse(client.IsRetired);

        // the payment ends: the client goes, and the next request makes a new one at once
        paymentScope.Dispose();
        Assert.IsTrue(client.IsRetired, "The retirement put off for the payment was not done as it ended.");
        var nextRequest = connection.GetReadyClient(TestCt);
        Assert.HasCount(2, clientSource.Clients);
        clientSource.Clients[1].NextConnect.SetResult();
        Assert.AreSame(clientSource.Clients[1], await Watch(nextRequest));
        Assert.ThrowsExactly<InvalidOperationException>(() => connection.BeginPayment(client));
    }

    // A purchase abandoned at its limit left its client, ready, whose listener could still answer that purchase: the
    // next purchase began on it
    [TestMethod]
    public async Task A_client_whose_purchase_was_abandoned_goes_as_its_payment_ends()
    {
        var clientSource = new TestClientSource();
        using var connection = new BillingConnection<TestClient>(clientSource, ConnectTimeout);
        var readyRequest = connection.GetReadyClient(TestCt);
        clientSource.Clients[0].NextConnect.SetResult();
        var client = await Watch(readyRequest);

        var paymentScope = connection.BeginPayment(client);
        paymentScope.RetireClient();
        Assert.IsFalse(client.IsRetired, "The client went before its payment ended.");
        paymentScope.Dispose();
        Assert.IsTrue(client.IsRetired);

        var nextRequest = connection.GetReadyClient(TestCt);
        Assert.HasCount(2, clientSource.Clients);
        clientSource.Clients[1].NextConnect.SetResult();
        Assert.AreSame(clientSource.Clients[1], await Watch(nextRequest));
    }

    // A request that waited for the connect while the connection was disposed got the client, retired by then
    [TestMethod]
    public async Task A_connection_disposed_during_its_connect_gives_no_client()
    {
        var clientSource = new TestClientSource();
        var connection = new BillingConnection<TestClient>(clientSource, ConnectTimeout);
        var request = connection.GetReadyClient(TestCt);

        connection.Dispose();
        clientSource.Clients[0].NextConnect.SetResult();

        await Assert.ThrowsExactlyAsync<ObjectDisposedException>(() => Watch(request));
        Assert.IsTrue(clientSource.Clients[0].IsRetired);
    }

    // A request during a retirement put off for a payment started a second connect on that client, which the class
    // rules out: Play answers it with an error at once, or never
    [TestMethod]
    public async Task A_client_owed_its_retirement_takes_no_second_connect()
    {
        var clientSource = new TestClientSource();
        using var connection = new BillingConnection<TestClient>(clientSource, ConnectTimeout);
        var readyRequest = connection.GetReadyClient(TestCt);
        clientSource.Clients[0].NextConnect.SetResult();
        var client = await Watch(readyRequest);

        // the client loses its connection under a payment, and its connect misses its deadline
        using var paymentScope = connection.BeginPayment(client);
        client.IsReady = false;
        client.NextConnect = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await Assert.ThrowsExactlyAsync<TimeoutException>(() => Watch(connection.GetReadyClient(TestCt)));

        // the next request fails at once, with no connect of its own
        var request = connection.GetReadyClient(TestCt);
        Assert.IsTrue(request.IsFaulted, "The request waited for a second connect.");
        await Assert.ThrowsExactlyAsync<TimeoutException>(() => request);
        Assert.AreEqual(2, client.ConnectCount);
    }

    // A client retired as its payment ended, while a request waited for its connect, was handed to that request once
    // the connect answered
    [TestMethod]
    public async Task A_client_retired_during_its_connect_is_never_handed_over()
    {
        var clientSource = new TestClientSource();
        using var connection = new BillingConnection<TestClient>(clientSource, ConnectTimeout);
        var readyRequest = connection.GetReadyClient(TestCt);
        clientSource.Clients[0].NextConnect.SetResult();
        var client = await Watch(readyRequest);

        // a payment whose flow was abandoned holds the client, which loses its connection, and a request connects it
        var paymentScope = connection.BeginPayment(client);
        paymentScope.RetireClient();
        client.IsReady = false;
        client.NextConnect = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var request = connection.GetReadyClient(TestCt);

        // the payment ends, which retires the client, and then its connect answers
        paymentScope.Dispose();
        Assert.IsTrue(client.IsRetired);
        client.NextConnect.SetResult();
        await Assert.ThrowsExactlyAsync<TimeoutException>(() => Watch(request));
    }
}
