using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.App.Android;

// Each shared report is a copy in a folder of its own, its content address's path its folder's and its name, so a
// recipient that opens a share late reads that share's report, not a later one of the same name. No Android type here:
// the tests build it too.
internal static class ReportCopies
{
    // Writes the copy, and gives its path under the reports' folder, as its content address names it.
    public static async Task<string> Save(string reportsPath, string fileName, byte[] content,
        CancellationToken cancellationToken)
    {
        // a file of the copy's folder, as the read takes its name back: a path would write outside it
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        if (!IsPlainFileName(fileName))
            throw new ArgumentException($"The report's name is no plain file name: {fileName}", nameof(fileName));

        var copyName = Guid.NewGuid().ToString("N");
        var folderPath = Path.Combine(reportsPath, copyName);
        Directory.CreateDirectory(folderPath);
        await FileUtils.WriteAllBytesAtomicAsync(Path.Combine(folderPath, fileName), content, cancellationToken)
            .ConfigureAwait(false);

        return $"{copyName}/{fileName}";
    }

    // The copy a content address's path names, or null where it names none, or anything but a file of a copy's folder.
    public static string? Find(string reportsPath, IReadOnlyList<string> pathSegments)
    {
        if (pathSegments is not [var copyName, var fileName] || !IsCopyName(copyName) || !IsPlainFileName(fileName))
            return null;

        var filePath = Path.Combine(reportsPath, copyName, fileName);
        return File.Exists(filePath) ? filePath : null;
    }

    private static bool IsCopyName(string name)
    {
        return name.Length == 32 && Guid.TryParseExact(name, "N", out _);
    }

    private static bool IsPlainFileName(string name)
    {
        return Path.GetFileName(name) == name && name is not ("." or "..") && name.Trim().Length > 0;
    }
}
