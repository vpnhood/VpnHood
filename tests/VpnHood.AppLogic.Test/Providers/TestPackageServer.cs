using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;
using VpnHood.AppLogic.Test.Daemon;

namespace VpnHood.AppLogic.Test.Providers;

// A release's package on a loopback server, for a desktop's download: a range answered as a CDN answers it, unless
// told to ignore ranges, a response cut after the bytes given, as a dropped connection cuts it, and one that brings a
// byte now and then after them, as a line that barely moves.
internal sealed class TestPackageServer : IDisposable
{
    private readonly TcpListener _listener;
    private readonly CancellationTokenSource _cancellation = new();
    private readonly byte[] _package;

    public TestPackageServer(byte[] package)
    {
        _package = package;
        _listener = new TcpListener(IPAddress.Loopback, 0);
        _listener.Start();
        _ = Serve(_cancellation.Token);
    }

    public Uri PackageUrl => new($"http://127.0.0.1:{((IPEndPoint)_listener.LocalEndpoint).Port}/Package.bin");

    // each request's Range header, null for one without
    public ConcurrentQueue<string?> Ranges { get; } = new();

    // the next response's body ends after these bytes
    public int? CutAfterBytes { get; set; }

    // the next response's body comes a byte at a time after these bytes, until the client goes
    public int? TrickleAfterBytes { get; set; }

    public bool IsRangeIgnored { get; set; }

    private async Task Serve(CancellationToken cancellationToken)
    {
        try {
            while (true) {
                using var socket = await _listener.AcceptSocketAsync(cancellationToken);
                await using var stream = new NetworkStream(socket, ownsSocket: false);
                var request = await TestHttpServer.ReadRequest(stream, cancellationToken);
                if (request == null)
                    continue;

                var range = request.Headers.GetValueOrDefault("Range");
                Ranges.Enqueue(range);
                var from = range != null && !IsRangeIgnored ? int.Parse(range["bytes=".Length..].TrimEnd('-')) : 0;
                var head = from >= _package.Length
                    ? $"HTTP/1.1 416 Range Not Satisfiable\r\nContent-Range: bytes */{_package.Length}\r\nContent-Length: 0\r\n"
                    : from > 0
                        ? $"HTTP/1.1 206 Partial Content\r\nContent-Range: bytes {from}-{_package.Length - 1}/{_package.Length}\r\n" +
                          $"Content-Length: {_package.Length - from}\r\n"
                        : $"HTTP/1.1 200 OK\r\nContent-Length: {_package.Length}\r\n";
                await stream.WriteAsync(Encoding.ASCII.GetBytes(head + "Accept-Ranges: bytes\r\nConnection: close\r\n\r\n"),
                    cancellationToken);

                var start = Math.Min(from, _package.Length);
                var count = Math.Max(_package.Length - from, 0);
                if (TrickleAfterBytes is { } trickleAfterBytes) {
                    TrickleAfterBytes = null;
                    await Trickle(stream, start, count, trickleAfterBytes, cancellationToken);
                    continue;
                }

                if (CutAfterBytes is { } cutAfterBytes) {
                    count = Math.Min(count, cutAfterBytes);
                    CutAfterBytes = null;
                }

                await stream.WriteAsync(_package.AsMemory(start, count), cancellationToken);
                socket.Shutdown(SocketShutdown.Both);
            }
        }
        catch (Exception) when (cancellationToken.IsCancellationRequested) {
            // stopped
        }
    }

    private async Task Trickle(Stream stream, int start, int count, int atOnceBytes,
        CancellationToken cancellationToken)
    {
        try {
            await stream.WriteAsync(_package.AsMemory(start, Math.Min(count, atOnceBytes)), cancellationToken);
            for (var i = atOnceBytes; i < count; i++) {
                await Task.Delay(100, cancellationToken);
                await stream.WriteAsync(_package.AsMemory(start + i, 1), cancellationToken);
            }
        }
        catch (IOException) {
            // the client went
        }
    }

    public void Dispose()
    {
        _cancellation.Cancel();
        _listener.Stop();
        _cancellation.Dispose();
    }
}
