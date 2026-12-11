using System.Text.Json;
using VpnHood.Core.Client.VpnServices.Abstractions.Exceptions;
using VpnHood.Core.Client.VpnServices.Abstractions.Messaging;
using VpnHood.Core.Client.VpnServices.Abstractions.Requests;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Streams;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Core.Client.VpnServices.Manager;

// The app's one channel to the VPN service: one request at a time, as the service's requests are short. Its close ends
// every request under way, a stop's disconnect too, as one whose caller set no time, as on iOS, would wait on after it
internal sealed class VpnServiceRequestChannel(
    IMessageClient messageClient,
    VpnServiceStateStore stateStore) : IDisposable
{
    private readonly AsyncLock _sendLock = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private bool _disposed;

    // answerTimeout: the answer's time from its send, not counting the wait for the request before it
    public async Task<ApiResponse<object>> Send(IApiRequest request, TimeSpan answerTimeout,
        CancellationToken cancellationToken)
    {
        using var requestCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
        using var scopeLock = await _sendLock.LockAsync(requestCts.Token).Vhc();

        // A state with an error takes no request, but a stop's disconnect, which a service still up must get: a
        // session's Disconnecting carries its error, and a live state a stop's reason. Read at the request's turn: the
        // state may have taken an error while it waited
        if (stateStore.ConnectionInfo.Error != null && request is not ApiDisconnectRequest)
            throw new VpnServiceNotReadyException("VpnService is not ready.");

        // build the request blob: [len][requestType][len][requestBody] (StreamUtils framing)
        using var requestStream = new MemoryStream();
        await StreamUtils.WriteObjectAsync(requestStream, request.GetType().Name, requestCts.Token).Vhc();
        await StreamUtils.WriteObjectAsync(requestStream, request, requestCts.Token).Vhc();

        // send via the transport; connection reuse and reconnection are handled by the message client
        var responseBuffer = await SendMessage(requestStream.ToArray(), answerTimeout, requestCts.Token).Vhc();

        // the response is raw ApiResponse JSON bytes (no framing)
        return JsonSerializer.Deserialize<ApiResponse<object>>(responseBuffer.Span)
               ?? throw new VpnServiceUnreachableException("VpnService returned an empty response.");
    }

    // One not answered in its time reads as unreachable, with a TimeoutException inside. One that fails as it is ended,
    // as by a connection its end cut, reads as ended, not as the service gone, which a stop would take for its end
    private async Task<Memory<byte>> SendMessage(Memory<byte> request, TimeSpan answerTimeout,
        CancellationToken cancellationToken)
    {
        using var answerTimeoutCts = new CancellationTokenSource(answerTimeout);
        using var answerCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, answerTimeoutCts.Token);
        try {
            return await messageClient.SendAsync(request, answerCts.Token).Vhc();
        }
        catch (OperationCanceledException ex) when (answerTimeoutCts.IsCancellationRequested &&
                                                    !cancellationToken.IsCancellationRequested) {
            throw new VpnServiceUnreachableException(
                $"VpnService did not answer in {answerTimeout.TotalSeconds} seconds.",
                new TimeoutException(ex.Message, ex));
        }
        catch (Exception ex) when (ex is not OperationCanceledException && cancellationToken.IsCancellationRequested) {
            throw new OperationCanceledException("The request was ended as it failed.", ex, cancellationToken);
        }
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        _disposeCts.TryCancel();
        _disposeCts.Dispose();
        messageClient.Dispose();
    }
}
