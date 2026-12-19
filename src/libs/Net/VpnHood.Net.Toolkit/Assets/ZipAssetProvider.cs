using System.IO.Compression;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Streams;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Net.Toolkit.Assets;

/// <summary>
/// Provides the entries of a zip as assets: extracted once into a folder named after the zip's stamp
/// (<see cref="ZipStamp"/>), and read from there as files.
/// </summary>
/// <remarks>
/// <para>
/// A start reads only the stamp in front of the zip, and the whole zip only to extract it; a zip without a stamp is
/// hashed whole instead, a pass over it before the first read. A name from outside the bytes would not do: a phone's
/// update unpacks the app again, changed or not, and a file's time and size are not reliable.
/// </para>
/// <para>
/// The extracted copy gets its marker in the background, once its files have reached the disk. A start that finds no
/// marker compares the files with the zip and writes what is missing or differs: the rest of an extraction the app's
/// end cut short, or what a device that went down left damaged.
/// </para>
/// <para>
/// The folder is the provider's: it tries to delete the other folders in it, so no other zip may be given it. Two
/// instances, or two processes, may extract the same zip at once, as each writes the same bytes to the same files.
/// </para>
/// </remarks>
/// <param name="zip">The zip.</param>
/// <param name="extractFolderPath">The folder the zip is extracted into, the provider's alone.</param>
public class ZipAssetProvider(IAsset zip, string extractFolderPath) : IAssetProvider
{
    private const string MarkerFileName = ".complete";
    private const int BufferSize = 81920;
    private readonly AsyncLock _extractLock = new();
    private FolderAssetProvider? _folder;

    // the marking waits for the app's start, which needs the disk itself; a test shortens it
    internal TimeSpan MarkDelay { get; init; } = TimeSpan.FromSeconds(10);

    // the marking under way or done, for a test to wait for
    internal Task MarkTask { get; private set; } = Task.CompletedTask;

    /// <inheritdoc/>
    /// <remarks>The first call extracts the zip, unless its version is there already.</remarks>
    public async Task<Stream> OpenReadAsync(string assetPath, CancellationToken cancellationToken)
    {
        var folder = _folder ?? await Extract(cancellationToken).Vhc();
        return await folder.OpenReadAsync(assetPath, cancellationToken).Vhc();
    }

    private async Task<FolderAssetProvider> Extract(CancellationToken cancellationToken)
    {
        using var lockResult = await _extractLock.LockAsync(cancellationToken).Vhc();
        if (_folder != null)
            return _folder;

        // This is the whole of a start that finds the marker, which is nearly every start but the first after the zip
        // changes. Hex digits, a stamp's or a hash's, so a folder name.
        var version = await ZipStamp.ReadAsync(zip, cancellationToken).Vhc();
        var folderPath = Path.Combine(extractFolderPath, version);
        var folder = new FolderAssetProvider(folderPath);
        var markerPath = Path.Combine(folderPath, MarkerFileName);
        if (!File.Exists(markerPath)) {
            Directory.CreateDirectory(folderPath);
            var filePaths = await ExtractEntries(folder, cancellationToken).Vhc();
            MarkTask = Mark(markerPath, filePaths);
        }

        DeleteOthers(version);
        _folder = folder;
        return folder;
    }

    // the paths of the copy's files
    private async Task<IReadOnlyList<string>> ExtractEntries(FolderAssetProvider folder,
        CancellationToken cancellationToken)
    {
        // An archive reads its directory from the end, so this read must rewind: a placed file does it where it lies,
        // and only a stream that cannot - an Android asset, an HTTP body - is bought into memory, which ZipArchive
        // would otherwise do itself, synchronously.
        var zipStream = await zip.OpenReadAsync(cancellationToken).Vhc();
        await using var seekable = await zipStream.ToMemoryStreamIfNotSeekableAsync(cancellationToken).Vhc();
        await using var archive = new ZipArchive(seekable, ZipArchiveMode.Read, leaveOpen: true);

        var filePaths = new List<string>();
        var entryBuffer = new byte[BufferSize];
        var fileBuffer = new byte[BufferSize];
        foreach (var entry in archive.Entries.Where(x => x.Name.Length > 0)) { // a folder's entry has no name
            var filePath = folder.GetFilePath(entry.FullName) ??
                           throw new InvalidDataException($"The zip's entry leads outside it. Entry: {entry.FullName}");

            await ExtractEntry(entry, filePath, entryBuffer, fileBuffer, cancellationToken).Vhc();
            filePaths.Add(filePath);
        }

        return filePaths;
    }

    // Writes only what differs. It compares the bytes, not the length: a power loss may leave a file of the right
    // length that holds zeros. Straight into its place, never under another name first: Windows refuses a move while
    // anything holds the file, as a scanner may for a moment after the write
    private static async Task ExtractEntry(ZipArchiveEntry entry, string filePath, Memory<byte> entryBuffer,
        Memory<byte> fileBuffer, CancellationToken cancellationToken)
    {
        if (Path.GetDirectoryName(filePath) is { } folderPath)
            Directory.CreateDirectory(folderPath);

        await using var entryStream = await entry.OpenAsync(cancellationToken).Vhc();
        using var file = OpenFile(filePath, FileMode.OpenOrCreate);
        var fileLength = RandomAccess.GetLength(file);
        var offset = 0L;
        while (true) {
            var count = await entryStream.ReadAtLeastAsync(entryBuffer, entryBuffer.Length, throwOnEndOfStream: false,
                cancellationToken).Vhc();

            if (count == 0)
                break;

            // a new file has nothing to compare
            var fileCount = offset < fileLength
                ? await RandomAccess.ReadAsync(file, fileBuffer[..count], offset, cancellationToken).Vhc()
                : 0;

            if (!fileBuffer.Span[..fileCount].SequenceEqual(entryBuffer.Span[..count]))
                await RandomAccess.WriteAsync(file, entryBuffer[..count], offset, cancellationToken).Vhc();

            offset += count;
        }

        if (fileLength > offset)
            RandomAccess.SetLength(file, offset);
    }

    // Once every file is on the disk, as a device that goes down before may lose what was written. Best-effort: where
    // it fails, as for a file that is gone, or the app ends first, the next start checks the files
    private async Task Mark(string markerPath, IReadOnlyList<string> filePaths)
    {
        try {
            await Task.Delay(MarkDelay).Vhc();
            foreach (var filePath in filePaths)
                FlushFile(filePath);

            await File.WriteAllTextAsync(markerPath, "").Vhc();
        }
        catch (Exception ex) {
            VhLogger.Instance.LogDebug(ex, "Could not mark the assets copy; the next start checks its files.");
        }
    }

    private static void FlushFile(string filePath)
    {
        using var file = OpenFile(filePath, FileMode.Open);
        RandomAccess.FlushToDisk(file); // on Windows, only a handle that may write can
    }

    // it lets every other in: another process may be writing the same bytes, and a reader may have the file open
    private static SafeFileHandle OpenFile(string filePath, FileMode mode)
    {
        return File.OpenHandle(filePath, mode, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete);
    }

    // the older versions' copies, once this one is whole
    private void DeleteOthers(string version)
    {
        var paths = Directory.EnumerateDirectories(extractFolderPath).Where(x => Path.GetFileName(x) != version);
        foreach (var path in paths)
            VhInvoker.TryInvoke("delete an old assets copy", LogLevel.Debug, () => {
                // the marker first: where the app ends half-way, a version that comes back must not trust what is left
                File.Delete(Path.Combine(path, MarkerFileName));
                Directory.Delete(path, true);
            });
    }
}
