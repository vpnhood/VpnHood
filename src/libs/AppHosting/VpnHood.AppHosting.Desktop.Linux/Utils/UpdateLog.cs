using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppHosting.Desktop.Linux.Utils;

// The log the installer's updater writes, whose last words say why an install failed
internal static class UpdateLog
{
    // Its last line that is not blank, trimmed, or null where there is none or no log. Read line by line: a long log is
    // never held whole, which a router's memory may not take
    public static async Task<string?> ReadLastLine(string path, CancellationToken cancellationToken)
    {
        if (!File.Exists(path))
            return null;

        string? lastLine = null;
        await foreach (var line in File.ReadLinesAsync(path, cancellationToken).Vhc()) {
            if (!string.IsNullOrWhiteSpace(line))
                lastLine = line;
        }

        return lastLine?.Trim();
    }
}
