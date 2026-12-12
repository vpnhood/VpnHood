using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppLogic.Stores.GooglePlay.Billing;

// The billing client and its connect, which every request joins, a caller's cancel ending its own wait alone. A connect
// has a deadline of its own, kept whether or not anyone still waits: one that misses it retires its client, still
// unready, and the next request makes a new client, as a second connect on a client whose first never answered has no
// recovery Play documents. A client with a payment under way is never retired: its listener has that payment's answer.
// A retirement the payment put off is done as the payment ends
internal sealed class BillingConnection<TClient>(IBillingClientSource<TClient> clientSource, TimeSpan connectTimeout)
    : IDisposable where TClient : class
{
    private readonly Lock _lock = new();
    private TClient? _client;
    private Task? _connect; // the client's connect under way, or its last
    private int _paymentCount; // the client's payments under way
    private bool _isRetireOwed; // a deadline found the client unready under a payment: it goes as the payments end
    private bool _isClientAbandoned; // a payment's flow was abandoned: it goes as the payments end, ready or not
    private bool _disposed;

    // the client, connected; where the connect fails or misses its deadline, its failure or a TimeoutException
    public async Task<TClient> GetReadyClient(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        TClient client;
        Task connect;
        lock (_lock) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            client = _client ??= clientSource.Create();
            if (clientSource.IsReady(client))
                return client;

            // a client whose connect missed its deadline under a payment takes no second connect, as the class says: it
            // goes as the payment ends, and the request after that makes a new one
            if (_isRetireOwed)
                throw new TimeoutException(
                    "The billing client did not connect in time; it is retired once its payment ends.");

            if (_connect is null or { IsCompleted: true })
                _connect = Connect(client);

            connect = _connect;
        }

        await connect.WaitAsync(cancellationToken).Vhc();

        // a connection disposed during the connect has retired the client, as a payment's end may have
        lock (_lock) {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!ReferenceEquals(client, _client))
                throw new TimeoutException("The billing client was retired during its connect.");
        }

        return client;
    }

    // A payment under way on the client, which keeps it until the scope is disposed. The client must be one this
    // connection gave
    public PaymentScope BeginPayment(TClient client)
    {
        lock (_lock) {
            if (!ReferenceEquals(client, _client))
                throw new InvalidOperationException("The billing client has been retired.");

            _paymentCount++;
            return new PaymentScope(this);
        }
    }

    private async Task Connect(TClient client)
    {
        try {
            await clientSource.Connect(client).WaitAsync(connectTimeout).Vhc();
        }
        catch (TimeoutException) {
            TryRetire(client);
            throw;
        }
    }

    // the client the deadline found still unready, unless it connected since; a payment puts it off to its end
    private void TryRetire(TClient client)
    {
        lock (_lock) {
            if (!ReferenceEquals(client, _client) || clientSource.IsReady(client))
                return;

            if (_paymentCount > 0) {
                _isRetireOwed = true;
                return;
            }

            Detach();
        }

        clientSource.Retire(client);
    }

    private void AbandonClient()
    {
        lock (_lock)
            _isClientAbandoned = true;
    }

    // the last payment's end does the retirement it put off: an abandoned flow's client, or one still unready
    private void EndPayment()
    {
        TClient? client;
        lock (_lock) {
            _paymentCount--;
            if (_paymentCount > 0)
                return;

            client = _client;
            var isRetired = _isClientAbandoned || _isRetireOwed && client != null && !clientSource.IsReady(client);
            _isRetireOwed = false;
            _isClientAbandoned = false;
            if (client == null || !isRetired)
                return;

            Detach();
        }

        clientSource.Retire(client);
    }

    private void Detach()
    {
        _client = null;
        _connect = null;
        _isRetireOwed = false;
        _isClientAbandoned = false;
    }

    public void Dispose()
    {
        TClient? client;
        lock (_lock) {
            if (_disposed)
                return;

            _disposed = true;
            client = _client;
            Detach();
        }

        if (client != null)
            clientSource.Retire(client);
    }

    // a payment under way, ended once
    public sealed class PaymentScope(BillingConnection<TClient> connection) : IDisposable
    {
        private bool _disposed;

        // The payment's flow was abandoned at its limit: its client takes no other, as its listener may still answer
        // this one, and goes as the payment ends. An ended payment marks nothing, as the client now may be another's
        public void RetireClient()
        {
            if (!Volatile.Read(ref _disposed))
                connection.AbandonClient();
        }

        public void Dispose()
        {
            if (!Interlocked.Exchange(ref _disposed, true))
                connection.EndPayment();
        }
    }
}
