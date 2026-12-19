using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using VpnHood.Net.Toolkit.Assets;

namespace VpnHood.Test.Tests;

[TestClass]
public class ZipAssetProviderTest : TestBase
{
    // Windows refuses a folder's move while something holds a file of it open, as a scanner may for a moment after
    // the write, which failed the first start after an install: the move is tried again
    [TestMethod]
    public async Task A_move_into_place_the_system_refuses_for_a_moment_is_tried_again()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var zipPath = await WriteZip(folderPath, stamped: true, "a.txt", "hello");
        var refusals = 2;
        var assetProvider = new ZipAssetProvider(new FileAsset(zipPath), Path.Combine(folderPath, "extracted")) {
            MoveDirectory = (source, destination) => {
                if (refusals-- > 0)
                    throw new UnauthorizedAccessException($"Access to the path '{source}' is denied.");

                Directory.Move(source, destination);
            }
        };

        Assert.AreEqual("hello", await ReadEntry(assetProvider, "a.txt"));
        Assert.AreEqual(-1, refusals, "moved at the third try");
    }

    // Another instance finished the version first, and each move met a refusal, not the folder that is there: the
    // finished copy is taken, where the move was tried again for five seconds and then failed.
    [TestMethod]
    public async Task A_finished_copy_in_place_is_taken_whichever_refusal_the_move_meets()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var zipPath = await WriteZip(folderPath, stamped: true, "a.txt", "hello");
        var moves = 0;
        var assetProvider = new ZipAssetProvider(new FileAsset(zipPath), Path.Combine(folderPath, "extracted")) {
            MoveDirectory = (source, destination) => {
                // the other instance's copy, its marker in it, lands as this move comes
                if (moves++ == 0)
                    foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories)) {
                        var target = Path.Combine(destination, Path.GetRelativePath(source, file));
                        Directory.CreateDirectory(Path.GetDirectoryName(target) ?? destination);
                        File.Copy(file, target);
                    }

                throw new UnauthorizedAccessException($"Access to the path '{source}' is denied.");
            }
        };

        Assert.AreEqual("hello", await ReadEntry(assetProvider, "a.txt"));
        Assert.AreEqual(1, moves, "the finished copy at once");
    }

    // a folder of the version without its marker, as a cleanup stopped half-way leaves, blocked the move into place for
    // good, as a move does not replace a folder
    [TestMethod]
    public async Task An_unfinished_copy_in_the_versions_place_is_replaced()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var extractPath = Path.Combine(folderPath, "extracted");
        var zipPath = await WriteZip(folderPath, stamped: true, "a.txt", "hello");
        var zip = new FileAsset(zipPath);
        var versionPath = Path.Combine(extractPath, await ZipStamp.ReadAsync(zip, TestCt));
        Directory.CreateDirectory(versionPath);
        await File.WriteAllTextAsync(Path.Combine(versionPath, "a.txt"), "half", TestCt);

        Assert.AreEqual("hello", await ReadEntry(new ZipAssetProvider(zip, extractPath), "a.txt"));
    }

    // a zip's entries are extracted once, then read from the copy as files
    [TestMethod]
    public async Task An_entry_reads_from_the_extracted_copy()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var zipPath = await WriteZip(folderPath, stamped: true, "dir/a.txt", "hello");
        var assetProvider = new ZipAssetProvider(new FileAsset(zipPath), Path.Combine(folderPath, "extracted"));

        Assert.AreEqual("hello", await ReadEntry(assetProvider, "dir/a.txt"));
    }

    // the device has gone down since the copy was made
    private static DateTime RestartedSince => DateTime.UtcNow.AddMinutes(1);

    // A phone that lost its power right after an update kept the copy's files with their length and zeros in them, and
    // the app then failed at each start, for good: until the copy is known to be on the disk, the start after it checks
    // them
    [TestMethod]
    public async Task A_copy_damaged_before_it_reached_the_disk_is_written_again()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var extractPath = Path.Combine(folderPath, "extracted");
        var zip = new FileAsset(await WriteZip(folderPath, stamped: true, new SortedList<string, string> {
            ["cut.txt"] = "whole", ["dir/gone.txt"] = "there", ["sound.txt"] = "sound", ["zeros.txt"] = "hello"
        }));

        var copyPath = Path.Combine(extractPath, await ZipStamp.ReadAsync(zip, TestCt));
        Assert.AreEqual("hello", await ReadEntry(new ZipAssetProvider(zip, extractPath), "zeros.txt"));

        var soundPath = Path.Combine(copyPath, "sound.txt");
        var soundTime = DateTime.UtcNow - TimeSpan.FromDays(1);
        File.SetLastWriteTimeUtc(soundPath, soundTime);
        await File.WriteAllBytesAsync(Path.Combine(copyPath, "zeros.txt"), new byte["hello".Length], TestCt);
        await File.WriteAllTextAsync(Path.Combine(copyPath, "cut.txt"), "wh", TestCt);
        File.Delete(Path.Combine(copyPath, "dir", "gone.txt"));

        var assetProvider = new ZipAssetProvider(zip, extractPath) { SystemStartTime = RestartedSince };
        Assert.AreEqual("hello", await ReadEntry(assetProvider, "zeros.txt"));
        Assert.AreEqual("there", await ReadEntry(assetProvider, "dir/gone.txt"));
        Assert.AreEqual("whole", await ReadEntry(assetProvider, "cut.txt"));
        Assert.AreEqual(soundTime, File.GetLastWriteTimeUtc(soundPath), "A sound file was written again.");
    }

    // The app's window and its service may share a copy: one's flush, which on Windows needs a handle that may write,
    // ended the other's check before the damaged files after it
    [TestMethod]
    public async Task A_copy_another_process_flushes_is_still_checked()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var extractPath = Path.Combine(folderPath, "extracted");
        var zip = new FileAsset(await WriteZip(folderPath, stamped: true,
            new SortedList<string, string> { ["a.txt"] = "flushed", ["b.txt"] = "hello" }));
        var copyPath = Path.Combine(extractPath, await ZipStamp.ReadAsync(zip, TestCt));
        Assert.AreEqual("hello", await ReadEntry(new ZipAssetProvider(zip, extractPath), "b.txt"));

        await File.WriteAllBytesAsync(Path.Combine(copyPath, "b.txt"), new byte["hello".Length], TestCt);
        using var flush = File.OpenHandle(Path.Combine(copyPath, "a.txt"), FileMode.Open, FileAccess.ReadWrite,
            FileShare.ReadWrite | FileShare.Delete);

        var assetProvider = new ZipAssetProvider(zip, extractPath) { SystemStartTime = RestartedSince };
        Assert.AreEqual("hello", await ReadEntry(assetProvider, "b.txt"));
    }

    // A check that failed was flushed and marked all the same, so its damaged files stayed for good
    [TestMethod]
    public async Task A_copy_whose_check_failed_is_checked_again()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var extractPath = Path.Combine(folderPath, "extracted");
        var zip = new FileAsset(await WriteZip(folderPath, stamped: true, "a.txt", "hello"));
        var copyPath = Path.Combine(extractPath, await ZipStamp.ReadAsync(zip, TestCt));
        Assert.AreEqual("hello", await ReadEntry(new ZipAssetProvider(zip, extractPath), "a.txt"));
        await File.WriteAllBytesAsync(Path.Combine(copyPath, "a.txt"), new byte["hello".Length], TestCt);

        // the zip gives its stamp, and fails for the check
        var failingProvider = new ZipAssetProvider(new StampOnlyAsset(zip), extractPath) {
            FlushDelay = TimeSpan.Zero, SystemStartTime = RestartedSince
        };

        Assert.AreEqual("\0\0\0\0\0", await ReadEntry(failingProvider, "a.txt"));
        await failingProvider.FlushTask.WaitAsync(TestCt);

        var assetProvider = new ZipAssetProvider(zip, extractPath) { SystemStartTime = RestartedSince };
        Assert.AreEqual("hello", await ReadEntry(assetProvider, "a.txt"));
    }

    private class StampOnlyAsset(IAsset asset) : IAsset
    {
        private bool _isStampRead;

        public Task<Stream> OpenReadAsync(CancellationToken cancellationToken)
        {
            return Interlocked.Exchange(ref _isStampRead, true)
                ? Task.FromException<Stream>(new IOException("Test: the zip cannot be read."))
                : asset.OpenReadAsync(cancellationToken);
        }
    }

    // A check that passed was made again at each start until one lived through the minute before the flush, and the app
    // waits for it at its start
    [TestMethod]
    public async Task A_copy_is_checked_once_after_a_restart()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var extractPath = Path.Combine(folderPath, "extracted");
        var zip = new FileAsset(await WriteZip(folderPath, stamped: true, "a.txt", "hello"));
        var copyPath = Path.Combine(extractPath, await ZipStamp.ReadAsync(zip, TestCt));
        Assert.AreEqual("hello", await ReadEntry(new ZipAssetProvider(zip, extractPath), "a.txt"));

        // a copy of before the restart, damaged by it
        var restartTime = DateTime.UtcNow.AddSeconds(-10);
        File.SetLastWriteTimeUtc(Path.Combine(copyPath, ".version"), restartTime.AddMinutes(-1));
        await File.WriteAllBytesAsync(Path.Combine(copyPath, "a.txt"), new byte["hello".Length], TestCt);
        var checkingProvider = new ZipAssetProvider(zip, extractPath) { SystemStartTime = restartTime };
        Assert.AreEqual("hello", await ReadEntry(checkingProvider, "a.txt"));

        // the app's next start, before any flush
        await File.WriteAllTextAsync(Path.Combine(copyPath, "a.txt"), "other", TestCt);
        var nextProvider = new ZipAssetProvider(zip, extractPath) { SystemStartTime = restartTime };
        Assert.AreEqual("other", await ReadEntry(nextProvider, "a.txt"));
    }

    // An app that ended has lost nothing it wrote, and a start pays for no check then
    [TestMethod]
    public async Task A_copy_is_not_checked_while_the_device_has_not_restarted()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var extractPath = Path.Combine(folderPath, "extracted");
        var zip = new FileAsset(await WriteZip(folderPath, stamped: true, "a.txt", "hello"));
        var copyPath = Path.Combine(extractPath, await ZipStamp.ReadAsync(zip, TestCt));
        Assert.AreEqual("hello", await ReadEntry(new ZipAssetProvider(zip, extractPath), "a.txt"));

        await File.WriteAllTextAsync(Path.Combine(copyPath, "a.txt"), "other", TestCt);
        Assert.AreEqual("other", await ReadEntry(new ZipAssetProvider(zip, extractPath), "a.txt"));
    }

    // Once the copy is on the disk, a start reads no more than the zip's stamp, also after a restart. A reader of the
    // copy never stops the flush, nor the flush a reader
    [TestMethod]
    public async Task A_flushed_copy_is_taken_as_it_stands()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var extractPath = Path.Combine(folderPath, "extracted");
        var zip = new FileAsset(await WriteZip(folderPath, stamped: true, "a.txt", "hello"));
        var assetProvider = new ZipAssetProvider(zip, extractPath) { FlushDelay = TimeSpan.Zero };
        await using (await assetProvider.OpenReadAsync("a.txt", TestCt))
            await assetProvider.FlushTask.WaitAsync(TestCt);

        var copyPath = Path.Combine(extractPath, await ZipStamp.ReadAsync(zip, TestCt));
        Assert.IsTrue(File.Exists(Path.Combine(copyPath, ".flushed")), "The copy was not flushed.");
        await File.WriteAllTextAsync(Path.Combine(copyPath, "a.txt"), "other", TestCt);
        var nextProvider = new ZipAssetProvider(zip, extractPath) { SystemStartTime = RestartedSince };
        Assert.AreEqual("other", await ReadEntry(nextProvider, "a.txt"));
    }

    // The stamp names the copy, and nothing else of the zip is read to tell it: the same stamp keeps
    // the copy whatever the bytes, and a new one extracts again, leaving no other copy behind.
    [TestMethod]
    public async Task The_stamp_names_the_copy()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var extractPath = Path.Combine(folderPath, "extracted");
        var zipPath = await WriteZip(folderPath, stamped: true, "a.txt", "first");
        var zip = new FileAsset(zipPath);
        var firstStamp = await ZipStamp.ReadAsync(zip, TestCt);
        Assert.AreEqual("first", await ReadEntry(new ZipAssetProvider(zip, extractPath), "a.txt"));
        Assert.IsTrue(Directory.Exists(Path.Combine(extractPath, firstStamp)));

        // new bytes under the same stamp: the copy stands
        await WriteZip(folderPath, stamped: true, "a.txt", "second");
        var secondStamp = await ZipStamp.ReadAsync(zip, TestCt);
        await SetStamp(zipPath, firstStamp);
        Assert.AreEqual("first", await ReadEntry(new ZipAssetProvider(zip, extractPath), "a.txt"));

        // a new stamp: extracted again, and the old copy goes
        await SetStamp(zipPath, secondStamp);
        Assert.AreEqual("second", await ReadEntry(new ZipAssetProvider(zip, extractPath), "a.txt"));
        CollectionAssert.AreEqual(new[] { secondStamp },
            Directory.GetDirectories(extractPath).Select(Path.GetFileName).ToArray());
    }

    // The cleanup after an extraction takes old versions and unfinished copies, but not a copy another instance is
    // writing at that moment: deleted under its writer, it would be finished and marked with files missing.
    [TestMethod]
    public async Task A_copy_another_instance_is_writing_is_left_alone_and_a_leftover_goes()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var extractPath = Path.Combine(folderPath, "extracted");
        var zipPath = await WriteZip(folderPath, stamped: true, "a.txt", "hello");

        var writingPath = Path.Combine(extractPath, $"0123456789abcdef.{Guid.NewGuid():N}.tmp");
        var leftoverPath = Path.Combine(extractPath, $"0123456789abcdef.{Guid.NewGuid():N}.tmp");
        var oldVersionPath = Path.Combine(extractPath, "fedcba9876543210");
        foreach (var path in new[] { writingPath, leftoverPath, oldVersionPath }) {
            Directory.CreateDirectory(path);
            await File.WriteAllTextAsync(Path.Combine(path, "a.txt"), "other", TestCt);
        }

        // the leftover's writer is long gone
        Directory.SetLastWriteTimeUtc(leftoverPath, DateTime.UtcNow - TimeSpan.FromHours(2));

        Assert.AreEqual("hello", await ReadEntry(new ZipAssetProvider(new FileAsset(zipPath), extractPath), "a.txt"));
        Assert.IsTrue(File.Exists(Path.Combine(writingPath, "a.txt")), "The copy being written was deleted.");
        Assert.IsFalse(Directory.Exists(leftoverPath));
        Assert.IsFalse(Directory.Exists(oldVersionPath));
    }

    // a zip without a stamp, a fork's packed by its own tool, still extracts, named by its hash
    [TestMethod]
    public async Task A_zip_without_a_stamp_still_extracts()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var extractPath = Path.Combine(folderPath, "extracted");
        var zipPath = await WriteZip(folderPath, stamped: false, "a.txt", "hello");
        var hash = Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(zipPath, TestCt)).AsSpan(0, 8));

        Assert.AreEqual("hello", await ReadEntry(new ZipAssetProvider(new FileAsset(zipPath), extractPath), "a.txt"));
        Assert.IsTrue(Directory.Exists(Path.Combine(extractPath, hash)));
    }

    private Task<string> WriteZip(string folderPath, bool stamped, string entryName, string text)
    {
        return WriteZip(folderPath, stamped, new SortedList<string, string> { [entryName] = text });
    }

    // the entries' names with their text, in the zip's order
    private async Task<string> WriteZip(string folderPath, bool stamped, SortedList<string, string> entries)
    {
        Directory.CreateDirectory(folderPath);
        var zipPath = Path.Combine(folderPath, "assets.zip");
        await using var fileStream = File.Create(zipPath);
        await using var archive = stamped
            ? new StampedZipArchive(fileStream)
            : new ZipArchive(fileStream, ZipArchiveMode.Create, leaveOpen: true);
        foreach (var (entryName, text) in entries) {
            await using var entryStream = await archive.CreateEntry(entryName).OpenAsync(TestCt);
            await using var writer = new StreamWriter(entryStream);
            await writer.WriteAsync(text);
        }

        return zipPath;
    }

    // the stamp's digits sit right after "VHSTAMP:"
    private async Task SetStamp(string zipPath, string stamp)
    {
        await using var stream = File.OpenWrite(zipPath);
        stream.Position = "VHSTAMP:".Length;
        await stream.WriteAsync(Encoding.ASCII.GetBytes(stamp), TestCt);
    }

    private async Task<string> ReadEntry(ZipAssetProvider assetProvider, string assetPath)
    {
        await using var stream = await assetProvider.OpenReadAsync(assetPath, TestCt);
        using var reader = new StreamReader(stream);
        return await reader.ReadToEndAsync(TestCt);
    }
}
