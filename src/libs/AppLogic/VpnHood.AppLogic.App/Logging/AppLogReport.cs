using System.Text;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppLogic.App.Logging;

/// <summary>
/// Provides the log the API answers and a shared report carries: the app's log, then the VPN service's, each under its
/// header, read while their loggers go on writing them. A log that is not there yet has no part, and one that cannot
/// be read leaves a line that says so in its place; the other still comes.
/// </summary>
/// <param name="appLogFilePath">The app's log file.</param>
/// <param name="vpnServiceLogFilePath">The VPN service's log file.</param>
public class AppLogReport(string appLogFilePath, string vpnServiceLogFilePath)
{
    /// <summary>The header above the app's log.</summary>
    public const string AppHeader = "VPN App Log";

    /// <summary>The header above the VPN service's log, which follows the app's.</summary>
    public const string VpnServiceHeader = "VPN Service Log";

    private const string HeaderRule = "-----------------------";

    // the lines above each log; an empty one before the service's, so its rule never ends the app log's last line
    private static readonly IReadOnlyList<string> AppHeaderLines = [HeaderRule, AppHeader, HeaderRule];
    private static readonly IReadOnlyList<string> VpnServiceHeaderLines = ["", HeaderRule, VpnServiceHeader, HeaderRule];

    /// <summary>Writes the two logs, each under its header, to a stream, and leaves it open.</summary>
    /// <param name="destination">The stream to write to.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <exception cref="ArgumentException"><paramref name="destination"/> is not writable.</exception>
    /// <exception cref="IOException"><paramref name="destination"/> could not be written.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public async Task CopyTo(Stream destination, CancellationToken cancellationToken)
    {
        await using var writer = new StreamWriter(destination, Encoding.UTF8, bufferSize: -1, leaveOpen: true);
        await CopyLog(writer, destination, appLogFilePath, AppHeaderLines, "application", cancellationToken).Vhc();
        await CopyLog(writer, destination, vpnServiceLogFilePath, VpnServiceHeaderLines, "vpn service",
            cancellationToken).Vhc();
    }

    private static async Task CopyLog(StreamWriter writer, Stream destination, string filePath,
        IReadOnlyList<string> headerLines, string logName, CancellationToken cancellationToken)
    {
        try {
            if (!File.Exists(filePath))
                return;

            foreach (var line in headerLines)
                await WriteLine(writer, line, cancellationToken).Vhc();

            await writer.FlushAsync(cancellationToken).Vhc();

            // shared, as its logger goes on writing it
            await using var logStream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            await logStream.CopyToAsync(destination, cancellationToken).Vhc();
            await destination.FlushAsync(cancellationToken).Vhc();
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested) {
            await WriteLine(writer, $"Error: Could not read {logName} log. {ex.Message}", cancellationToken).Vhc();
            await writer.FlushAsync(cancellationToken).Vhc();
        }
    }

    // StreamWriter's string form takes no token
    private static Task WriteLine(StreamWriter writer, string line, CancellationToken cancellationToken)
    {
        return writer.WriteLineAsync(line.AsMemory(), cancellationToken);
    }
}
