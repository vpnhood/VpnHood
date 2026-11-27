using System.Diagnostics;
using System.IO.Compression;
using Microsoft.Extensions.Logging;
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
/// The folder is the provider's: it tries to delete the other folders in it, so no other zip may be given it. Two instances, or
/// two processes, each write their copy to a folder of their own and move it into place, and a version already there is
/// taken as it stands; a race between them is not fully guarded.
/// </para>
/// <para>
/// A move the system refuses for a moment, as Windows does while a scanner holds a file just written, is tried again
/// for about five seconds; a folder of the version without its marker, as a cleanup stopped half-way leaves, is
/// replaced.
/// </para>
/// </remarks>
/// <param name="zip">The zip.</param>
/// <param name="extractFolderPath">The folder the zip is extracted into, the provider's alone.</param>
public class ZipAssetProvider(IAsset zip, string extractFolderPath) : IAssetProvider
{
    private const string MarkerFileName = ".version";
    private const string TempExtension = ".tmp";

    // Windows refuses a folder's move while anything holds one of its files open, as a scanner or the indexer may for a
    // moment after the write: the move is tried again for about five seconds, its wait doubling, where the first start
    // after an install failed with it, 3 to 17 times in 6,000 on one machine.
    private static readonly TimeSpan MoveRetryTime = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan FirstMoveRetryDelay = TimeSpan.FromMilliseconds(50);
    private static readonly TimeSpan MaxMoveRetryDelay = TimeSpan.FromMilliseconds(500);

    // No extraction takes this long, so an unfinished copy older than this is a leftover: its writer is gone.
    private static readonly TimeSpan UnfinishedCopyTimeout = TimeSpan.FromHours(1);
    private readonly SemaphoreSlim _extractLock = new(1, 1);
    private FolderAssetProvider? _folder;

    // the move into place, which a test makes fail as Windows does
    internal Action<string, string> MoveDirectory { get; init; } = Directory.Move;

    /// <inheritdoc/>
    /// <remarks>The first call extracts the zip, unless its version is there already.</remarks>
    public async Task<Stream> OpenReadAsync(string assetPath, CancellationToken cancellationToken)
    {
        var folder = _folder ?? await Extract(cancellationToken).Vhc();
        return await folder.OpenReadAsync(assetPath, cancellationToken).Vhc();
    }

    private async Task<FolderAssetProvider> Extract(CancellationToken cancellationToken)
    {
        await _extractLock.WaitAsync(cancellationToken).Vhc();
        try {
            if (_folder != null)
                return _folder;

            // This is the whole of a start that finds the version already extracted, which is every
            // start but the first after the zip changes. Hex digits, a stamp's or a hash's, so a
            // folder name.
            var version = await ZipStamp.ReadAsync(zip, cancellationToken).Vhc();

            var folderPath = Path.Combine(extractFolderPath, version);
            if (!IsExtracted(folderPath)) {
                // An archive reads its directory from the end, so this read must rewind: a placed
                // file does it where it lies, and only a stream that cannot - an Android asset, an
                // HTTP body - is bought into memory, which ZipArchive would otherwise do itself,
                // synchronously.
                var zipStream = await zip.OpenReadAsync(cancellationToken).Vhc();
                await using var seekable = await zipStream.ToMemoryStreamIfNotSeekableAsync(cancellationToken).Vhc();

                // A folder of this copy's own, so two extractions running at once - a second instance,
                // a second process - write to different places and neither sees the other's half-copy.
                var tempPath = Path.Combine(extractFolderPath, $"{version}.{Guid.NewGuid():N}{TempExtension}");
                try {
                    await using (var archive = new ZipArchive(seekable, ZipArchiveMode.Read, leaveOpen: true))
                        await archive.ExtractToDirectoryAsync(tempPath, overwriteFiles: true, cancellationToken).Vhc();

                    // last, so a folder that has it is a folder that was finished
                    await File.WriteAllTextAsync(Path.Combine(tempPath, MarkerFileName), version, cancellationToken)
                        .Vhc();
                }
                catch {
                    // a copy that failed goes now, where each start that failed left one for an hour
                    VhInvoker.TryInvoke("delete the unfinished assets copy", LogLevel.Debug,
                        () => Directory.Delete(tempPath, true));

                    throw;
                }

                await MoveIntoPlace(tempPath, folderPath, cancellationToken).Vhc();
            }

            // What is left of older versions, and of copies that never finished. After the move, not
            // before: a reader of this version must never lose the folder under it.
            DeleteOthers(extractFolderPath, version);

            _folder = new FolderAssetProvider(folderPath);
            return _folder;
        }
        finally {
            _extractLock.Release();
        }
    }

    // The move itself tells whether the other one got there first, at any moment up to it: a look before the move
    // could still miss it. Its copy is this copy, since the name stands for the bytes.
    private async Task MoveIntoPlace(string tempPath, string folderPath, CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();
        var delay = FirstMoveRetryDelay;
        try {
            while (true) {
                try {
                    MoveDirectory(tempPath, folderPath);
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException && IsExtracted(folderPath)) {
                    VhInvoker.TryInvoke("delete the extra assets copy", LogLevel.Debug,
                        () => Directory.Delete(tempPath, true));
                    return;
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException &&
                                           stopwatch.Elapsed < MoveRetryTime) {
                    // A folder of this version without its marker, which a cleanup stopped half-way leaves, is no
                    // copy, and it blocked the move for good. A finished copy is never one: the marker comes first.
                    if (Directory.Exists(folderPath) && !IsExtracted(folderPath))
                        VhInvoker.TryInvoke("delete an unfinished assets copy in the way", LogLevel.Debug,
                            () => Directory.Delete(folderPath, true));

                    VhLogger.Instance.LogDebug(ex, "Could not move the assets copy into place; trying again.");
                    await Task.Delay(delay, cancellationToken).Vhc();
                    delay = TimeSpan.FromTicks(Math.Min(delay.Ticks * 2, MaxMoveRetryDelay.Ticks));
                }
            }
        }
        catch {
            // the copy that never got into place goes now, where it waited an hour for a later start's cleanup
            VhInvoker.TryInvoke("delete the assets copy that could not be moved", LogLevel.Debug,
                () => Directory.Delete(tempPath, true));
            throw;
        }
    }

    private static bool IsExtracted(string folderPath)
    {
        return File.Exists(Path.Combine(folderPath, MarkerFileName));
    }

    private static void DeleteOthers(string extractFolderPath, string version)
    {
        if (!Directory.Exists(extractFolderPath))
            return;

        foreach (var path in Directory.EnumerateDirectories(extractFolderPath)) {
            if (Path.GetFileName(path) == version)
                continue;

            // A copy another instance is writing right now, of this version or another, is left alone: deleted
            // under its writer, it would lose the files written so far and still be finished and marked. Told by
            // its age, as a writer's folder is new.
            if (path.EndsWith(TempExtension, StringComparison.Ordinal) &&
                DateTime.UtcNow - Directory.GetLastWriteTimeUtc(path) < UnfinishedCopyTimeout)
                continue;

            VhInvoker.TryInvoke("delete an old assets copy", LogLevel.Debug, () => Directory.Delete(path, true));
        }
    }
}
