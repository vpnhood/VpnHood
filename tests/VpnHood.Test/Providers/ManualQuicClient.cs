using VpnHood.Net.Quic.Abstractions;

namespace VpnHood.Test.Providers;

// A QUIC client whose connects the test answers one by one: each waits for its answer, or for its cancel
public sealed class ManualQuicClient : IQuicClient
{
    private readonly List<TaskCompletionSource<IQuicConnection>> _connects = [];
    public int CanceledCount; // the connects their callers gave up

    public int ConnectCount {
        get {
            lock (_connects)
                return _connects.Count;
        }
    }

    // the connect at this place, in the order they came
    public TaskCompletionSource<IQuicConnection> GetConnect(int index)
    {
        lock (_connects)
            return _connects[index];
    }

    public async ValueTask<IQuicConnection> ConnectAsync(QuicClientConnectOptions options,
        CancellationToken cancellationToken)
    {
        var connect = new TaskCompletionSource<IQuicConnection>(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_connects)
            _connects.Add(connect);

        try {
            return await connect.Task.WaitAsync(cancellationToken);
        }
        catch (OperationCanceledException) {
            Interlocked.Increment(ref CanceledCount);
            throw;
        }
    }
}
