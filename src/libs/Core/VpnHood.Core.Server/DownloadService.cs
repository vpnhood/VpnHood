using System.Security.Cryptography;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Core.Server.ProbeResistance;
using VpnHood.Core.Tunneling;
using VpnHood.Core.Tunneling.Connections;

namespace VpnHood.Core.Server;

//todo: add test
internal class DownloadService(string? downloadsPath)
{
    private const string RandomFileName = "random";
    private const int DefaultRandomSizeMb = 50;
    public string? DownloadPath => downloadsPath;

    /// <summary>
    /// Tries to serve a download file from the specified URL path.
    /// </summary>
    /// <param name="streamConnection">The stream connection to write the response to.</param>
    /// <param name="httpRequestLine">The HTTP request line (e.g., "GET /downloads/file.txt HTTP/1.1").</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>True if the request was handled, false if not applicable.</returns>
    public async Task<bool> TryServeDownloadAsync(IStreamConnection streamConnection, string httpRequestLine,
        CancellationToken cancellationToken)
    {
        // Check if downloads path is configured
        if (string.IsNullOrEmpty(downloadsPath))
            return false;

        // Parse the request line to get the path
        // Expected format: "GET /downloads/filename HTTP/1.1"
        var parts = httpRequestLine.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
            return false;

        var method = parts[0];
        var urlPath = parts[1];

        // Only handle GET requests
        if (!method.Equals("GET", StringComparison.OrdinalIgnoreCase))
            return false;

        // Check if the path starts with /downloads/
        if (!urlPath.StartsWith("/downloads/", StringComparison.OrdinalIgnoreCase))
            return false;

        // Resolve the file path
        var filePath = ResolveFilePath(downloadsPath, urlPath, out var relativePath, out var queryString);
        if (filePath == null) {
            VhLogger.Instance.LogDebug(GeneralEventId.Request,
                "Download file not found or invalid path. UrlPath: {UrlPath}", urlPath);
            return false;
        }

        // Handle random with size parameter
        var isRandomFile = Path.GetFileNameWithoutExtension(relativePath)
            .Equals(RandomFileName, StringComparison.OrdinalIgnoreCase);
        if (isRandomFile) {
            var sizeMb = ParseSizeParameter(queryString, DefaultRandomSizeMb);
            await ServeRandomDataAsync(streamConnection, sizeMb, cancellationToken).Vhc();
            return true;
        }

        // Serve the actual file
        await ServeFileAsync(streamConnection, filePath, cancellationToken).Vhc();
        return true;
    }

    private static int ParseSizeParameter(string queryString, int defaultValue)
    {
        // Parse query string for size parameter (e.g., "size=10" for 10MB)
        if (string.IsNullOrEmpty(queryString))
            return defaultValue;

        var parameters = queryString.Split('&', StringSplitOptions.RemoveEmptyEntries);
        foreach (var param in parameters) {
            var keyValue = param.Split('=', 2);
            if (keyValue.Length == 2 &&
                keyValue[0].Equals("size", StringComparison.OrdinalIgnoreCase) &&
                int.TryParse(keyValue[1], out var size) &&
                size > 0) {
                // Limit to reasonable size (e.g., 1024MB = 1GB)
                return Math.Min(size, 1024);
            }
        }

        return defaultValue;
    }

    private static async Task ServeRandomDataAsync(IStreamConnection streamConnection, int sizeMb,
        CancellationToken cancellationToken)
    {
        var totalBytes = (long)sizeMb * 1024 * 1024;

        VhLogger.Instance.LogInformation(GeneralEventId.Request,
            "Download started for random data. SizeMB: {SizeMb}, RemoteEp: {RemoteEp}",
            sizeMb, VhLogger.Format(streamConnection.RemoteEndPoint));

        // Write HTTP response header
        var response = WebReplies.Download(totalBytes, "application/octet-stream", RandomFileName);
        await streamConnection.Stream.WriteAsync(response, cancellationToken).Vhc();

        // Write random data in chunks
        const int chunkSize = 64 * 1024; // 64KB chunks
        var buffer = new byte[chunkSize];
        var bytesRemaining = totalBytes;

        while (bytesRemaining > 0) {
            cancellationToken.ThrowIfCancellationRequested();

            var bytesToWrite = (int)Math.Min(chunkSize, bytesRemaining);
            RandomNumberGenerator.Fill(buffer.AsSpan(0, bytesToWrite));
            await streamConnection.Stream.WriteAsync(buffer.AsMemory(0, bytesToWrite), cancellationToken).Vhc();
            bytesRemaining -= bytesToWrite;
        }

        streamConnection.PreventReuse();
        await streamConnection.DisposeAsync().Vhc();

        VhLogger.Instance.LogInformation(GeneralEventId.Request,
            "Download completed for random data. SizeMB: {SizeMb}, RemoteEp: {RemoteEp}",
            sizeMb, VhLogger.Format(streamConnection.RemoteEndPoint));
    }

    private static async Task ServeFileAsync(IStreamConnection streamConnection, string filePath,
        CancellationToken cancellationToken)
    {
        var fileInfo = new FileInfo(filePath);

            // Log download start
        VhLogger.Instance.LogInformation(GeneralEventId.Request,
            "Download started. FileName: {FileName}, Size: {Size}, RemoteEp: {RemoteEp}",
            fileInfo.FullName, fileInfo.Length, VhLogger.Format(streamConnection.RemoteEndPoint));

        // Determine content type
        var contentType = MimeTypeUtils.GetContentType(fileInfo.FullName);

        // Write HTTP response header
        var response = WebReplies.Download(fileInfo.Length, contentType, fileInfo.Name);
        await streamConnection.Stream.WriteAsync(response, cancellationToken).Vhc();

        // Stream the file content
        await using var fileStream = new FileStream(fileInfo.FullName, FileMode.Open, FileAccess.Read, FileShare.Read,
            bufferSize: 64 * 1024, useAsync: true);
        await fileStream.CopyToAsync(streamConnection.Stream, cancellationToken).Vhc();

        // Log download completion
        streamConnection.PreventReuse();
        await streamConnection.DisposeAsync().Vhc();

        // Log download completion
        VhLogger.Instance.LogInformation(GeneralEventId.Request,
            "Download completed. FileName: {FileName}, RemoteEp: {RemoteEp}",
            fileInfo.FullName, VhLogger.Format(streamConnection.RemoteEndPoint));

    }

    internal static string? ResolveFilePath(string downloadsPath, string urlPath, out string relativePath, out string queryString)
    {
        relativePath = string.Empty;
        queryString = string.Empty;

        if (!urlPath.StartsWith("/downloads/", StringComparison.OrdinalIgnoreCase))
            return null;

        var pathAfterDownloads = urlPath["/downloads/".Length..];
        var queryIndex = pathAfterDownloads.IndexOf('?');
        relativePath = queryIndex >= 0 ? pathAfterDownloads[..queryIndex] : pathAfterDownloads;
        queryString = queryIndex >= 0 ? pathAfterDownloads[(queryIndex + 1)..] : string.Empty;

        // the name as the URL escapes it, a space as %20, decoded before the folder check below, never after it
        relativePath = Uri.UnescapeDataString(relativePath);

        // Sanitize to allow nested folders but prevent traversal
        relativePath = relativePath.TrimStart('/');
        if (string.IsNullOrWhiteSpace(relativePath))
            return null;

        var rootFullPath = Path.GetFullPath(downloadsPath);

        // a name no path can take, as one with a null character, is no file, at Debug as probes send such names;
        // Path.Combine checks no character, and an out parameter such as relativePath can't go into a lambda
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

        // Check if the file exists. Random file is a virtual file and must exist to prevent fingerprinting
        if (!File.Exists(filePath))
            return null;

        return filePath;
    }
}
