using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Web;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.Portal.Authentication;

/// <summary>
/// Takes the answer of a sign-in's page on a computer, where any browser can bring it: at a port of the computer's own that is
/// free, for as long as the one sign-in goes on (RFC 8252, section 7.3).
/// </summary>
/// <remarks>
/// Every program on the computer, and every page in its browsers, can call there. So nothing is taken but the answer that the
/// caller knows as its own, and whatever else comes is told that nothing is there.
/// </remarks>
internal sealed class LoopbackPageListener : IDisposable
{
    private const string CallbackPath = "/signed-in";
    private const int MaxRequestLength = 16 * 1024;
    private static readonly TimeSpan RequestTimeout = TimeSpan.FromSeconds(10);

    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private readonly TaskCompletionSource<Uri> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private bool _disposed;

    /// <summary>The address that the page leads the browser to with its answer.</summary>
    public Uri CallbackUri { get; }

    /// <summary>The whole address of the answer, once it has come; canceled where this can listen no more.</summary>
    public Task<Uri> Answer => _answer.Task;

    public LoopbackPageListener()
    {
        _listener.Start();
        CallbackUri = new Uri($"http://{_listener.LocalEndpoint}{CallbackPath}");
    }

    /// <param name="isAnswer">Whether an address is the answer of the caller's own sign-in.</param>
    /// <param name="nextUrl">Where the browser goes on to then, or <see langword="null"/> for a mark on an empty page.</param>
    public void Start(Func<Uri, bool> isAnswer, Uri? nextUrl)
    {
        _ = AcceptAll(isAnswer, nextUrl, _cancellationTokenSource.Token);
    }

    private async Task AcceptAll(Func<Uri, bool> isAnswer, Uri? nextUrl, CancellationToken cancellationToken)
    {
        try {
            // beside each other: a browser may open a connection ahead and say nothing in it
            while (true) {
                var client = await _listener.AcceptTcpClientAsync(cancellationToken).Vhc();
                _ = TryHandle(client, isAnswer, nextUrl, cancellationToken);
            }
        }
        catch (Exception ex) {
            if (!_disposed && !cancellationToken.IsCancellationRequested)
                VhLogger.Instance.LogWarning(ex, "The sign-in's page can bring its answer no more.");
        }
        finally {
            _listener.Stop();
            _answer.TrySetCanceled();
        }
    }

    private async Task TryHandle(TcpClient client, Func<Uri, bool> isAnswer, Uri? nextUrl, CancellationToken cancellationToken)
    {
        using var handledClient = client;
        Uri? answer = null;
        try {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(RequestTimeout);
            await using var stream = client.GetStream();
            var requestUri = await ReadRequestUri(stream, timeoutCts.Token).Vhc();
            if (requestUri?.AbsolutePath == CallbackPath && isAnswer(requestUri))
                answer = requestUri;

            await stream.WriteAsync(CreateResponse(answer, nextUrl), timeoutCts.Token).Vhc();
        }
        catch (Exception ex) {
            VhLogger.Instance.LogDebug(ex, "A request at the sign-in's address could not be answered.");
        }
        finally {
            // The browser first, as whoever waits closes this once it has the answer. A browser that is gone by then has
            // brought it all the same.
            if (answer != null)
                _answer.TrySetResult(answer);
        }
    }

    // null for what is no page's request
    private async Task<Uri?> ReadRequestUri(Stream stream, CancellationToken cancellationToken)
    {
        // to the empty line that ends its headers, of which the first line alone is looked at
        var buffer = new byte[MaxRequestLength];
        var length = 0;
        while (length < buffer.Length) {
            var readLength = await stream.ReadAsync(buffer.AsMemory(length), cancellationToken).Vhc();
            if (readLength == 0)
                return null;

            length += readLength;
            if (buffer.AsSpan(0, length).IndexOf("\r\n\r\n"u8) >= 0)
                break;
        }

        var firstLine = Encoding.ASCII.GetString(buffer, 0, length).Split("\r\n")[0].Split(' ');
        return firstLine is ["GET", ['/', ..] pathAndQuery, _] && Uri.TryCreate(CallbackUri, pathAndQuery, out var uri) &&
               uri.Authority == CallbackUri.Authority
            ? uri
            : null;
    }

    private static byte[] CreateResponse(Uri? answer, Uri? nextUrl)
    {
        // A mark that every language reads, on a page that is dark where its browser is. Whether the sign-in is good, the app
        // says.
        var mark = answer != null && HttpUtility.ParseQueryString(answer.Query)["code"] != null ? "&#10003;" : "&#10005;";
        var page = "<!doctype html><html><head><meta charset=\"utf-8\"><meta name=\"color-scheme\" content=\"light dark\">" +
                   $"<title>{mark}</title></head><body style=\"font-size:96px;text-align:center;margin-top:20vh\">{mark}</body></html>";

        var head = answer == null ? "404 Not Found" : nextUrl != null ? $"302 Found\r\nLocation: {nextUrl.AbsoluteUri}" : "200 OK";
        var body = answer != null && nextUrl == null ? page : "";
        return Encoding.UTF8.GetBytes(
            $"HTTP/1.1 {head}\r\nContent-Type: text/html; charset=utf-8\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\n" +
            $"Cache-Control: no-store\r\nReferrer-Policy: no-referrer\r\nConnection: close\r\n\r\n{body}");
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        _cancellationTokenSource.TryCancel();
        _listener.Dispose();
        _cancellationTokenSource.Dispose();
        _answer.TrySetCanceled();
    }
}
