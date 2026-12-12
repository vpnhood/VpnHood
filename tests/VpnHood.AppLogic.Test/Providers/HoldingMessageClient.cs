using VpnHood.Core.Client.VpnServices.Abstractions.Messaging;
using VpnHood.Net.Toolkit.Streams;

namespace VpnHood.AppLogic.Test.Providers;

// The app's channel to its VPN service, at which a test can hold one kind of request: such a request waits there until
// the test lets it go, then goes as any other
public class HoldingMessageClient(IMessageClient messageClient) : IMessageClient
{
    private readonly TaskCompletionSource _held = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _released = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private volatile string? _heldRequestType;

    // completes as the first request of the held kind reaches the gate
    public Task Held => _held.Task;

    public void Hold(string requestType)
    {
        _heldRequestType = requestType;
    }

    public void Release()
    {
        _released.TrySetResult();
    }

    public async Task<Memory<byte>> SendAsync(Memory<byte> request, CancellationToken cancellationToken)
    {
        if (_heldRequestType is { } heldRequestType) {
            using var requestStream = new MemoryStream(request.ToArray());
            var requestType = await StreamUtils.ReadObjectAsync<string>(requestStream, cancellationToken);
            if (requestType == heldRequestType) {
                _held.TrySetResult();
                await _released.Task.WaitAsync(cancellationToken);
            }
        }

        return await messageClient.SendAsync(request, cancellationToken);
    }

    public void Dispose()
    {
        messageClient.Dispose();
    }
}
