using System.Collections.Concurrent;
using VpnHood.Core.Client.VpnServices.Abstractions.Messaging;
using VpnHood.Net.Toolkit.Streams;

namespace VpnHood.Test.Device;

// The app's channel to a VPN service a test plays: each request goes to the handler by its type, and the handler answers
// or fails it as the service or its transport would. The requests are counted by type
public class ScriptedMessageClient(Func<string, CancellationToken, Task<Memory<byte>>> answer) : IMessageClient
{
    private readonly ConcurrentQueue<string> _requestTypes = new();

    // the requests so far, by type, in the order they came
    public IReadOnlyList<string> RequestTypes => _requestTypes.ToArray();

    public int Count(string requestType)
    {
        return _requestTypes.Count(x => x == requestType);
    }

    public async Task<Memory<byte>> SendAsync(Memory<byte> request, CancellationToken cancellationToken)
    {
        using var requestStream = new MemoryStream(request.ToArray());
        var requestType = await StreamUtils.ReadObjectAsync<string>(requestStream, cancellationToken);
        _requestTypes.Enqueue(requestType);
        return await answer(requestType, cancellationToken);
    }

    public void Dispose()
    {
    }
}
