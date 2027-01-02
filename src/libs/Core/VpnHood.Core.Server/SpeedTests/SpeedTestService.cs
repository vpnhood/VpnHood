using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Common.Tokens;
using VpnHood.Core.Server.ProbeResistance;
using VpnHood.Core.Tunneling;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.Core.Server.SpeedTests;

// A page and plain endpoints under /speedtest/{key}/ that measure the connection to this server without the VPN.
// Every request that names the key is answered here, its errors too. Any other, a wrong key's included, is no speed
// test's: it meets the web front's 401, so a probe can't find the feature
internal class SpeedTestService
{
    private const string PathPrefix = "/speedtest/";
    private const string PageName = "VhSpeedTestPage.html";
    private const int MinKeyLength = 4;
    private const long DefaultDownloadSize = 100_000_000;
    private const long MaxTransferSize = 1_000_000_000;
    private const int MaxTransferCount = 16; // the whole server's, so testers who share a key leave the VPN room
    private const long TransferLogStep = 10_000_000_000; // so an operator sees a key in heavy use, which a new one ends
    private const int ChunkSize = 64 * 1024;
    private static readonly TimeSpan TransferTimeout = TimeSpan.FromMinutes(5);

    // a peer gone without a word, as a phone that changed networks, frees its transfer's slot by this
    private static readonly TimeSpan IdleTimeout = TimeSpan.FromSeconds(30);
    private static readonly Lazy<byte[]> Page = new(ReadPage);
    private static readonly Lazy<byte[]> CompressedPage = new(() => Compress(Page.Value));

    // sent again and again: TLS encrypts it, so nothing on the way can compress it, and no CPU goes on fresh bytes
    private static readonly byte[] RandomBlock = RandomNumberGenerator.GetBytes(ChunkSize);
    private byte[][] _keys = []; // its own, and the one its server's secret gives; none while it is off
    private int _transferCount;
    private long _transferredBytes;

    // An empty key turns the speed test off, as a local file may for its fleet's. A key that breaks the rule leaves it
    // off, not the server; how long a key is past the rule's 4 characters, and so how guessable, is its operator's
    // choice. While it is on, the key the server's secret gives opens it too, as an app makes it from its access key
    public void Configure(string? key, byte[] serverSecret)
    {
        if (!string.IsNullOrEmpty(key) && !IsValidKey(key))
            VhLogger.Instance.LogWarning(
                "The speed test is off: its key takes at least {MinKeyLength} letters, digits, '-' or '_'.",
                MinKeyLength);

        byte[][] keys = !string.IsNullOrEmpty(key) && IsValidKey(key)
            ? [Encoding.ASCII.GetBytes(key), Encoding.ASCII.GetBytes(SpeedTestKeys.FromServerSecret(serverSecret))]
            : [];

        // a key the server takes already keeps its bytes, as a transfer ends once the key it came by is no longer one
        var oldKeys = Volatile.Read(ref _keys);
        Volatile.Write(ref _keys, keys
            .Select(newKey => oldKeys.FirstOrDefault(oldKey => oldKey.AsSpan().SequenceEqual(newKey)) ?? newKey)
            .ToArray());
    }

    // A request line for the log: a speed test's address holds a key, maybe one this server no longer takes
    public static string GetLogLine(HttpRequestHead request)
    {
        return WebReplies.RequestPath(request.Target).StartsWith(PathPrefix, StringComparison.OrdinalIgnoreCase)
            ? $"{request.Method} {PathPrefix}*** HTTP/1.{(request.IsHttp10 ? 0 : 1)}"
            : request.RequestLine;
    }

    // What the connection does once the reply is out; null where the request names no key of ours, which the caller
    // answers as any other
    public async Task<WebFrontNext?> TryServe(HttpReadStream stream, HttpRequestHead request,
        IPEndPoint remoteEndPoint, CancellationToken cancellationToken)
    {
        var key = FindKey(request.Target, out var endpoint);
        if (key == null)
            return null;

        return endpoint switch {
            "" => await ServePage(stream, request, remoteEndPoint, cancellationToken).Vhc(),
            "ping" => await ServePing(stream, request, cancellationToken).Vhc(),
            "download" => await ServeDownload(stream, request, key, remoteEndPoint, cancellationToken).Vhc(),
            "upload" => await ServeUpload(stream, request, key, remoteEndPoint, cancellationToken).Vhc(),
            _ => await ReplyError(stream, request, 404, "Not Found",
                "No such endpoint: the speed test has ping, download and upload.", null, cancellationToken).Vhc()
        };
    }

    // the characters a link's address holds as they are
    private static bool IsValidKey(string key) =>
        key.Length >= MinKeyLength && key.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    // the key the address names, the speed test's own or the one an app makes from its access key, and the endpoint
    // after it; null where it names none
    private byte[]? FindKey(string target, out string endpoint)
    {
        foreach (var key in Volatile.Read(ref _keys)) {
            if (TryGetEndpoint(target, key, out endpoint))
                return key;
        }

        endpoint = "";
        return null;
    }

    // The endpoint after the key, "" for the page, where the path names the key: the path as Kestrel hands it to a
    // route, its literal parts in any case, the key in its own
    private static bool TryGetEndpoint(string target, byte[] key, out string endpoint)
    {
        endpoint = "";
        var path = WebReplies.RequestPath(target);
        if (!path.StartsWith(PathPrefix, StringComparison.OrdinalIgnoreCase))
            return false;

        var rest = path[PathPrefix.Length..];
        var slash = rest.IndexOf('/');
        var pathKey = Encoding.UTF8.GetBytes(slash < 0 ? rest : rest[..slash]);
        if (!CryptographicOperations.FixedTimeEquals(pathKey, key))
            return false;

        endpoint = slash < 0 ? "" : rest[(slash + 1)..].ToLowerInvariant();
        return true;
    }

    private static async Task<WebFrontNext> ServePage(HttpReadStream stream, HttpRequestHead request,
        IPEndPoint remoteEndPoint, CancellationToken cancellationToken)
    {
        if (!IsGetOrHead(request))
            return await ReplyError(stream, request, 405, "Method Not Allowed", "Use GET.", "Allow: GET, HEAD",
                cancellationToken).Vhc();

        VhLogger.Instance.LogInformation(GeneralEventId.Request, "The speed test page is served. RemoteEp: {RemoteEp}",
            VhLogger.Format(remoteEndPoint));

        // the page's address holds the key, which no link may carry away, and no other site may run it in a frame
        const string headers = "Referrer-Policy: no-referrer\r\nX-Frame-Options: DENY";

        // it holds its words in every language, and whoever tests a slow line would wait for them all
        var isCompressed = AcceptsGzip(request);
        var page = isCompressed ? CompressedPage.Value : Page.Value;
        var head = Head(200, "OK", page.Length, WebReplies.ConnectionHeader(request), "text/html; charset=utf-8",
            isCompressed ? headers + "\r\nContent-Encoding: gzip" : headers);
        if (!await WebFront.TryWrite(stream, request.IsHead ? head : [.. head, .. page], cancellationToken).Vhc())
            return WebFrontNext.Reset;

        return await WebFront.EndRequest(stream, request, cancellationToken).Vhc();
    }

    private static async Task<WebFrontNext> ServePing(HttpReadStream stream, HttpRequestHead request,
        CancellationToken cancellationToken)
    {
        if (!IsGetOrHead(request))
            return await ReplyError(stream, request, 405, "Method Not Allowed", "Use GET.", "Allow: GET, HEAD",
                cancellationToken).Vhc();

        var head = Head(200, "OK", 0, WebReplies.ConnectionHeader(request), "text/plain", null);
        if (!await WebFront.TryWrite(stream, head, cancellationToken).Vhc())
            return WebFrontNext.Reset;

        return await WebFront.EndRequest(stream, request, cancellationToken).Vhc();
    }

    private async Task<WebFrontNext> ServeDownload(HttpReadStream stream, HttpRequestHead request, byte[] key,
        IPEndPoint remoteEndPoint, CancellationToken cancellationToken)
    {
        if (!IsGetOrHead(request))
            return await ReplyError(stream, request, 405, "Method Not Allowed", "Use GET.", "Allow: GET, HEAD",
                cancellationToken).Vhc();

        var size = ParseDownloadSize(request.Target);
        if (size == null)
            return await ReplyError(stream, request, 400, "Bad Request",
                $"bytes must be a whole number from 0 to {MaxTransferSize}.", null, cancellationToken).Vhc();

        if (!TryEnterTransfer())
            return await ReplyBusy(stream, request, cancellationToken).Vhc();

        try {
            VhLogger.Instance.LogDebug(GeneralEventId.Request,
                "A speed test download starts. Bytes: {Bytes}, RemoteEp: {RemoteEp}",
                size.Value, VhLogger.Format(remoteEndPoint));

            var ended = await SendDownload(stream, request, size.Value, key, cancellationToken).Vhc();
            if (ended != null)
                return ended.Value;
        }
        finally {
            ExitTransfer();
        }

        return await WebFront.EndRequest(stream, request, cancellationToken).Vhc();
    }

    // Null where the whole body went out. Where it did not, the connection ends, as nothing may follow a body shorter
    // than its length: a close where a limit of ours or a new key ended it, which curl reports as cut short, unlike the
    // reset a censor sends; a reset where the write failed
    private async Task<WebFrontNext?> SendDownload(HttpReadStream stream, HttpRequestHead request, long size,
        byte[] key, CancellationToken cancellationToken)
    {
        using var timeoutCts = new CancellationTokenSource(TransferTimeout);
        using var idleCts = new CancellationTokenSource();
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, idleCts.Token,
            cancellationToken);

        long sent = 0;
        try {
            var head = Head(200, "OK", size, WebReplies.ConnectionHeader(request), "application/octet-stream", null);
            idleCts.CancelAfter(IdleTimeout);
            if (!await WebFront.TryWrite(stream, head, linkedCts.Token).Vhc())
                return WebFrontNext.Reset;

            for (var remaining = request.IsHead ? 0 : size; remaining > 0;) {
                if (!IsKey(key))
                    return WebFrontNext.Close;

                var count = (int)Math.Min(ChunkSize, remaining);
                idleCts.CancelAfter(IdleTimeout);
                if (!await WebFront.TryWrite(stream, RandomBlock.AsMemory(0, count), linkedCts.Token).Vhc())
                    return WebFrontNext.Reset;

                remaining -= count;
                sent += count;
            }

            return null;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) {
            return WebFrontNext.Close;
        }
        finally {
            CountTransferred(sent);
        }
    }

    private async Task<WebFrontNext> ServeUpload(HttpReadStream stream, HttpRequestHead request, byte[] key,
        IPEndPoint remoteEndPoint, CancellationToken cancellationToken)
    {
        if (request.Method != "POST")
            return await ReplyError(stream, request, 405, "Method Not Allowed", "Use POST.", "Allow: POST",
                cancellationToken).Vhc();

        if (request.IsChunked)
            return await ReplyError(stream, request, 411, "Length Required",
                "Send the upload with a Content-Length.", null, cancellationToken).Vhc();

        var length = request.ContentLength ?? 0;
        if (length > MaxTransferSize)
            return await ReplyError(stream, request, 413, "Payload Too Large",
                $"An upload takes at most {MaxTransferSize} bytes.", null, cancellationToken).Vhc();

        if (!TryEnterTransfer())
            return await ReplyBusy(stream, request, cancellationToken).Vhc();

        try {
            VhLogger.Instance.LogDebug(GeneralEventId.Request,
                "A speed test upload starts. Bytes: {Bytes}, RemoteEp: {RemoteEp}",
                length, VhLogger.Format(remoteEndPoint));

            // curl asks before a body over 1 MB, then waits a second for the answer
            if (length > 0 && ExpectsContinue(request) &&
                !await WebFront.TryWrite(stream, "HTTP/1.1 100 Continue\r\n\r\n"u8.ToArray(), cancellationToken).Vhc())
                return WebFrontNext.Reset;

            if (!await ReadBody(stream, length, key, cancellationToken).Vhc())
                return WebFrontNext.Close;
        }
        finally {
            ExitTransfer();
        }

        // the body is read already, so the connection goes on unless the request asked to close it
        var body = Encoding.ASCII.GetBytes(string.Create(CultureInfo.InvariantCulture, $"{{\"bytes\":{length}}}"));
        byte[] reply = [.. Head(200, "OK", body.Length, WebReplies.ConnectionHeader(request), "application/json", null),
            .. body];
        if (!await WebFront.TryWrite(stream, reply, cancellationToken).Vhc())
            return WebFrontNext.Reset;

        return request.KeepAlive ? WebFrontNext.NextRequest : WebFrontNext.Close;
    }

    // The body read and dropped; false where it ended early, stalled, ran past its time or outlived its key
    private async Task<bool> ReadBody(HttpReadStream stream, long length, byte[] key,
        CancellationToken cancellationToken)
    {
        using var timeoutCts = new CancellationTokenSource(TransferTimeout);
        using var idleCts = new CancellationTokenSource();
        using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(timeoutCts.Token, idleCts.Token,
            cancellationToken);

        var buffer = new byte[ChunkSize];
        long received = 0;
        try {
            for (var remaining = length; remaining > 0;) {
                if (!IsKey(key))
                    return false;

                idleCts.CancelAfter(IdleTimeout);
                var read = await stream.ReadAsync(buffer.AsMemory(0, (int)Math.Min(ChunkSize, remaining)),
                    linkedCts.Token).Vhc();

                if (read == 0)
                    return false;

                remaining -= read;
                received += read;
            }

            return true;
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested &&
                                   (ex is OperationCanceledException or IOException || WebFront.IsDisconnect(ex))) {
            return false;
        }
        finally {
            CountTransferred(received);
        }
    }

    // a key replaced or turned off ends the transfers it let in, so a new key ends a shared one's use at once
    private bool IsKey(byte[] key) => Array.IndexOf(Volatile.Read(ref _keys), key) >= 0;

    private void CountTransferred(long bytes)
    {
        var total = Interlocked.Add(ref _transferredBytes, bytes);
        if ((total - bytes) / TransferLogStep != total / TransferLogStep)
            VhLogger.Instance.LogInformation(GeneralEventId.Request,
                "The speed test has carried {Gigabytes} GB since the server started.", total / 1_000_000_000);
    }

    // the size asked by "bytes", the default where there is none; null where it is no whole number in range
    private static long? ParseDownloadSize(string target)
    {
        var queryStart = target.IndexOf('?');
        if (queryStart < 0)
            return DefaultDownloadSize;

        foreach (var parameter in target[(queryStart + 1)..].Split('&', StringSplitOptions.RemoveEmptyEntries)) {
            var pair = parameter.Split('=', 2);
            if (!pair[0].Equals("bytes", StringComparison.OrdinalIgnoreCase))
                continue;

            return pair.Length == 2 &&
                   long.TryParse(pair[1], NumberStyles.None, CultureInfo.InvariantCulture, out var size) &&
                   size <= MaxTransferSize
                ? size
                : null;
        }

        return DefaultDownloadSize;
    }

    private bool TryEnterTransfer()
    {
        if (Interlocked.Increment(ref _transferCount) <= MaxTransferCount)
            return true;

        Interlocked.Decrement(ref _transferCount);
        return false;
    }

    private void ExitTransfer() => Interlocked.Decrement(ref _transferCount);

    private static bool IsGetOrHead(HttpRequestHead request) => request.Method == "GET" || request.IsHead;

    private static bool AcceptsGzip(HttpRequestHead request) =>
        request.Headers.TryGetValue("Accept-Encoding", out var encodings) &&
        encodings.Split(',').Any(x => StringWithQualityHeaderValue.TryParse(x.Trim(), out var encoding) &&
                                      encoding.Value.Equals("gzip", StringComparison.OrdinalIgnoreCase) &&
                                      encoding.Quality != 0);

    private static bool ExpectsContinue(HttpRequestHead request) =>
        !request.IsHttp10 && request.Headers.TryGetValue("Expect", out var expect) &&
        expect.Contains("100-continue", StringComparison.OrdinalIgnoreCase);

    private static Task<WebFrontNext> ReplyBusy(HttpReadStream stream, HttpRequestHead request,
        CancellationToken cancellationToken) =>
        ReplyError(stream, request, 503, "Service Unavailable",
            "The server is busy with other speed tests. Try again in a minute.", "Retry-After: 60", cancellationToken);

    // An error closes the connection after the body the request carries, where the web front would drain it, as a close
    // before it may reach the sender as a reset that loses the reply; a body that waits to be asked for never comes
    private static async Task<WebFrontNext> ReplyError(HttpReadStream stream, HttpRequestHead request, int statusCode,
        string reason, string message, string? header, CancellationToken cancellationToken)
    {
        var body = Encoding.ASCII.GetBytes(message + "\n");
        var head = Head(statusCode, reason, body.Length, "close", "text/plain; charset=utf-8", header);
        if (!await WebFront.TryWrite(stream, request.IsHead ? head : [.. head, .. body], cancellationToken).Vhc())
            return WebFrontNext.Reset;

        if (ExpectsContinue(request))
            return WebFrontNext.Close;

        return await WebFront.EndRequest(stream, request, cancellationToken).Vhc() == WebFrontNext.Reset
            ? WebFrontNext.Reset
            : WebFrontNext.Close;
    }

    // the headers in Kestrel's order, then the speed test's own; nothing it sends may be kept by a cache
    private static byte[] Head(int statusCode, string reason, long contentLength, string? connection,
        string contentType, string? headers)
    {
        var head = new StringBuilder();
        head.Append(CultureInfo.InvariantCulture, $"HTTP/1.1 {statusCode} {reason}\r\n");
        head.Append(CultureInfo.InvariantCulture, $"Content-Length: {contentLength}\r\n");
        if (connection != null) head.Append($"Connection: {connection}\r\n");
        head.Append($"Content-Type: {contentType}\r\n");
        head.Append(CultureInfo.InvariantCulture, $"Date: {DateTime.UtcNow:r}\r\n");
        head.Append("Server: Kestrel\r\n");
        head.Append("Cache-Control: no-store\r\n");
        if (headers != null) head.Append(headers).Append("\r\n");
        head.Append("\r\n");
        return Encoding.ASCII.GetBytes(head.ToString());
    }

    private static byte[] ReadPage()
    {
        using var stream = typeof(SpeedTestService).Assembly.GetManifestResourceStream(PageName) ??
                           throw new InvalidOperationException($"The speed test page is not embedded: {PageName}");
        using var memoryStream = new MemoryStream();
        stream.CopyTo(memoryStream);
        return memoryStream.ToArray();
    }

    private static byte[] Compress(byte[] page)
    {
        using var memoryStream = new MemoryStream();
        using (var gzipStream = new GZipStream(memoryStream, CompressionLevel.SmallestSize, leaveOpen: true))
            gzipStream.Write(page);

        return memoryStream.ToArray();
    }
}
