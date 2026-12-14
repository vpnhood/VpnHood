using System.Net;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Core.Server.ProbeResistance;
using VpnHood.Core.Tunneling;

namespace VpnHood.Core.Server;

// The downloads folder's files, as Kestrel's static files serve them: the connection stays as Kestrel keeps it, which a
// probe compares with a web server's
internal class DownloadService(string? downloadsPath)
{
    private const int ChunkSize = 64 * 1024;
    public string? DownloadPath => downloadsPath;

    // What the connection does once the download is out, as after the web front's own replies; null where the request
    // is no download, which the caller answers as any other
    public async Task<WebFrontNext?> TryServeDownload(HttpReadStream stream, HttpRequestHead request,
        IPEndPoint remoteEndPoint, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(downloadsPath) ||
            !request.Method.Equals("GET", StringComparison.OrdinalIgnoreCase) ||
            !request.Target.StartsWith("/downloads/", StringComparison.OrdinalIgnoreCase))
            return null;

        var filePath = ResolveFilePath(downloadsPath, request.Target);
        if (filePath == null) {
            VhLogger.Instance.LogDebug(GeneralEventId.Request,
                "Download file not found or invalid path. UrlPath: {UrlPath}", request.Target);

            return null;
        }

        // opened before its reply is made: a file gone since the check is no download, and the open file's length
        // is the one the reply declares. Closed once it is sent, before the request's body is drained, which may wait
        var fileStream = VhInvoker.TryInvoke("open a download", LogLevel.Debug,
            () => new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read, bufferSize: ChunkSize,
                useAsync: true));

        if (fileStream == null)
            return null;

        await using (fileStream) {
            if (!await SendFile(stream, request, fileStream, remoteEndPoint, cancellationToken).Vhc())
                return WebFrontNext.Reset;
        }

        return await WebFront.EndRequest(stream, request, cancellationToken).Vhc();
    }

    // Exactly the bytes the reply declares, as a file may change while it is sent, each write bounded as the web
    // front's replies are, so a stalled reader does not hold the connection and the file. False where it was cut short,
    // which ends the connection, as nothing may follow a body shorter than its length
    private static async Task<bool> SendFile(HttpReadStream stream, HttpRequestHead request, FileStream fileStream,
        IPEndPoint remoteEndPoint, CancellationToken cancellationToken)
    {
        var fileLength = fileStream.Length;
        VhLogger.Instance.LogInformation(GeneralEventId.Request,
            "Download started. FileName: {FileName}, Size: {Size}, RemoteEp: {RemoteEp}",
            fileStream.Name, fileLength, VhLogger.Format(remoteEndPoint));

        var head = WebReplies.Download(request, fileLength, MimeTypeUtils.GetContentType(fileStream.Name),
            Path.GetFileName(fileStream.Name));

        var buffer = CreateBuffer(head);
        var filled = head.Length;
        for (var bytesRemaining = fileLength; bytesRemaining > 0;) {
            var read = await fileStream.ReadAsync(
                buffer.AsMemory(filled, (int)Math.Min(ChunkSize, bytesRemaining)), cancellationToken).Vhc();

            if (read == 0 ||
                !await WebFront.TryWrite(stream, buffer.AsMemory(0, filled + read), cancellationToken).Vhc()) {
                VhLogger.Instance.LogDebug(GeneralEventId.Request,
                    "The download ended before its end, as the file got shorter or the write did not get through. " +
                    "FileName: {FileName}", fileStream.Name);

                return false;
            }

            bytesRemaining -= read;
            filled = 0;
        }

        // an empty file's reply is its head alone
        if (filled > 0 && !await WebFront.TryWrite(stream, buffer.AsMemory(0, filled), cancellationToken).Vhc())
            return false;

        VhLogger.Instance.LogInformation(GeneralEventId.Request,
            "Download completed. FileName: {FileName}, RemoteEp: {RemoteEp}",
            fileStream.Name, VhLogger.Format(remoteEndPoint));

        return true;
    }

    // The reply's head goes out with the body's first bytes, in one TLS record where they fit, as Kestrel sends a
    // file: a head in a record of its own tells a probe the two servers apart
    private static byte[] CreateBuffer(byte[] head)
    {
        var buffer = new byte[head.Length + ChunkSize];
        head.CopyTo(buffer, 0);
        return buffer;
    }

    internal static string? ResolveFilePath(string downloadsPath, string urlPath)
    {
        if (!urlPath.StartsWith("/downloads/", StringComparison.OrdinalIgnoreCase))
            return null;

        var pathAfterDownloads = urlPath["/downloads/".Length..];
        var queryIndex = pathAfterDownloads.IndexOf('?');
        var relativePath = queryIndex >= 0 ? pathAfterDownloads[..queryIndex] : pathAfterDownloads;

        // the name as the URL escapes it, a space as %20, decoded before the folder check below, never after it
        relativePath = Uri.UnescapeDataString(relativePath);

        // Sanitize to allow nested folders but prevent traversal
        relativePath = relativePath.TrimStart('/');
        if (string.IsNullOrWhiteSpace(relativePath))
            return null;

        var rootFullPath = Path.GetFullPath(downloadsPath);

        // a name no path can take, as one with a null character, is no file, at Debug as probes send such names;
        // Path.Combine checks no character
        var combinedPath = Path.Combine(rootFullPath, relativePath);
        var filePath = VhInvoker.TryInvoke("resolve a download's path", LogLevel.Debug,
            () => Path.GetFullPath(combinedPath));

        if (filePath == null)
            return null;

        // Inside the folder, by its path and a separator: the bare path let a sibling folder whose name begins with it
        // through, such as downloads-private. Case counts, as on Linux another case is another folder
        if (!Path.EndsInDirectorySeparator(rootFullPath))
            rootFullPath += Path.DirectorySeparatorChar;

        if (!filePath.StartsWith(rootFullPath, StringComparison.Ordinal))
            return null;

        if (!File.Exists(filePath))
            return null;

        return filePath;
    }
}
