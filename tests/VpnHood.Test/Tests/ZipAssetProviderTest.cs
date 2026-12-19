using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using VpnHood.Net.Toolkit.Assets;

namespace VpnHood.Test.Tests;

[TestClass]
public class ZipAssetProviderTest : TestBase
{
    // longer than the provider's buffer, so it is compared in more than one part
    private static string LongText { get; } = string.Concat(Enumerable.Range(0, 40_000).Select(x => $"{x:D5}"));

    // a zip's entries are extracted once, then read from the copy as files
    [TestMethod]
    public async Task An_entry_reads_from_the_extracted_copy()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var zipPath = await WriteZip(folderPath, stamped: true, "dir/a.txt", "hello");
        var assetProvider = new ZipAssetProvider(new FileAsset(zipPath), Path.Combine(folderPath, "extracted"));

        Assert.AreEqual("hello", await ReadEntry(assetProvider, "dir/a.txt"));
    }

    // A start that ended half-way leaves files missing and one cut short, and a phone that lost its power right after
    // an update left files of the right length that hold zeros, at which the app failed at each start, for good. What
    // is whole stays as it is, so a slow phone's next start has less to do
    [TestMethod]
    public async Task A_copy_without_its_marker_gets_what_it_lacks()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var extractPath = Path.Combine(folderPath, "extracted");
        var entries = new SortedList<string, string> {
            ["cut.txt"] = "whole", ["dir/gone.txt"] = "there", ["empty.txt"] = "", ["long.txt"] = LongText,
            ["longer.txt"] = "short", ["sound.txt"] = "sound", ["zeros.txt"] = "hello"
        };

        var zip = new FileAsset(await WriteZip(folderPath, stamped: true, entries));
        var copyPath = await GetCopyPath(zip, extractPath);
        Directory.CreateDirectory(copyPath);
        await File.WriteAllTextAsync(Path.Combine(copyPath, "cut.txt"), "wh", TestCt);
        await File.WriteAllTextAsync(Path.Combine(copyPath, "longer.txt"), "short and more", TestCt);
        await File.WriteAllBytesAsync(Path.Combine(copyPath, "zeros.txt"), new byte["hello".Length], TestCt);

        // zeros from the middle to the end, as where the first pages had reached the disk
        var longBytes = Encoding.ASCII.GetBytes(LongText);
        longBytes.AsSpan(longBytes.Length / 2).Clear();
        await File.WriteAllBytesAsync(Path.Combine(copyPath, "long.txt"), longBytes, TestCt);

        var soundPath = Path.Combine(copyPath, "sound.txt");
        var soundTime = DateTime.UtcNow - TimeSpan.FromDays(1);
        await File.WriteAllTextAsync(soundPath, "sound", TestCt);
        File.SetLastWriteTimeUtc(soundPath, soundTime);
        soundTime = File.GetLastWriteTimeUtc(soundPath); // as the file system keeps it

        var assetProvider = new ZipAssetProvider(zip, extractPath);
        foreach (var (entryName, text) in entries)
            Assert.AreEqual(text, await ReadEntry(assetProvider, entryName), entryName);

        Assert.AreEqual(soundTime, File.GetLastWriteTimeUtc(soundPath), "A whole file was written again.");
    }

    // An extraction that failed, as where the zip could not be read to its end, goes on at the next read
    [TestMethod]
    public async Task An_extraction_that_failed_goes_on_at_the_next_read()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var zip = new FileAsset(await WriteZip(folderPath, stamped: true, "a.txt", "hello"));
        var assetProvider = new ZipAssetProvider(new FailingOnceAsset(zip), Path.Combine(folderPath, "extracted"));

        await Assert.ThrowsExactlyAsync<IOException>(() => ReadEntry(assetProvider, "a.txt"));
        Assert.AreEqual("hello", await ReadEntry(assetProvider, "a.txt"));
    }

    // It gives the zip's stamp, then fails the first read of the zip itself
    private class FailingOnceAsset(IAsset asset) : IAsset
    {
        private int _reads;

        public Task<Stream> OpenReadAsync(CancellationToken cancellationToken)
        {
            return Interlocked.Increment(ref _reads) == 2
                ? Task.FromException<Stream>(new IOException("Test: the zip cannot be read."))
                : asset.OpenReadAsync(cancellationToken);
        }
    }

    // Two processes may start on a new zip at once, and one's files are then written, flushed and read by the other
    [TestMethod]
    public async Task Extractions_at_once_leave_one_whole_copy()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var extractPath = Path.Combine(folderPath, "extracted");
        var entries = new SortedList<string, string> { ["long.txt"] = LongText };
        for (var i = 0; i < 30; i++)
            entries[$"dir{i % 3}/{i}.txt"] = $"text {i}";

        var zip = new FileAsset(await WriteZip(folderPath, stamped: true, entries));
        await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Task.Run(async () => {
            var assetProvider = new ZipAssetProvider(zip, extractPath) { MarkDelay = TimeSpan.Zero };
            foreach (var (entryName, text) in entries)
                Assert.AreEqual(text, await ReadEntry(assetProvider, entryName), entryName);

            await assetProvider.MarkTask.WaitAsync(TestCt);
        }, TestCt)));

        AssertMarked(await GetCopyPath(zip, extractPath));
    }

    // Once the copy is on the disk, a start reads no more than the zip's stamp. A reader of the copy never stops the
    // marking's flush, nor the flush a reader
    [TestMethod]
    public async Task A_copy_with_its_marker_is_taken_as_it_stands()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var extractPath = Path.Combine(folderPath, "extracted");
        var zip = new FileAsset(await WriteZip(folderPath, stamped: true, "a.txt", "hello"));
        var assetProvider = new ZipAssetProvider(zip, extractPath) { MarkDelay = TimeSpan.Zero };
        await using (await assetProvider.OpenReadAsync("a.txt", TestCt))
            await assetProvider.MarkTask.WaitAsync(TestCt);

        var copyPath = await GetCopyPath(zip, extractPath);
        AssertMarked(copyPath);
        await File.WriteAllTextAsync(Path.Combine(copyPath, "a.txt"), "other", TestCt);
        Assert.AreEqual("other", await ReadEntry(new ZipAssetProvider(zip, extractPath), "a.txt"));
    }

    // a copy that lost a file before its marking is not whole, and the next start writes the file again
    [TestMethod]
    public async Task A_copy_that_lost_a_file_gets_no_marker()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var extractPath = Path.Combine(folderPath, "extracted");
        var zip = new FileAsset(await WriteZip(folderPath, stamped: true, "a.txt", "hello"));
        var assetProvider = new ZipAssetProvider(zip, extractPath) { MarkDelay = TimeSpan.FromSeconds(1) };
        Assert.AreEqual("hello", await ReadEntry(assetProvider, "a.txt"));

        var copyPath = await GetCopyPath(zip, extractPath);
        File.Delete(Path.Combine(copyPath, "a.txt"));
        await assetProvider.MarkTask.WaitAsync(TestCt);
        Assert.IsFalse(File.Exists(Path.Combine(copyPath, ".complete")), "A copy with a file missing has its marker.");
        Assert.AreEqual("hello", await ReadEntry(new ZipAssetProvider(zip, extractPath), "a.txt"));
    }

    // the folder is the provider's alone, and a zip's entry writes nowhere else
    [TestMethod]
    public async Task An_entry_that_leads_outside_the_copy_is_refused()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var zip = new FileAsset(await WriteZip(folderPath, stamped: true, "../../outside.txt", "hello"));

        await Assert.ThrowsExactlyAsync<InvalidDataException>(() =>
            ReadEntry(new ZipAssetProvider(zip, Path.Combine(folderPath, "extracted")), "a.txt"));

        Assert.IsFalse(File.Exists(Path.Combine(folderPath, "outside.txt")));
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
        var firstProvider = new ZipAssetProvider(zip, extractPath) { MarkDelay = TimeSpan.Zero };
        Assert.AreEqual("first", await ReadEntry(firstProvider, "a.txt"));
        await firstProvider.MarkTask.WaitAsync(TestCt);
        AssertMarked(Path.Combine(extractPath, firstStamp));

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

    // an older version's copy goes once the new one serves, and so does a copy an earlier release left half-written
    [TestMethod]
    public async Task The_other_copies_are_deleted()
    {
        var folderPath = Path.Combine(TestHelper.WorkingPath, Guid.NewGuid().ToString());
        var extractPath = Path.Combine(folderPath, "extracted");
        var zip = new FileAsset(await WriteZip(folderPath, stamped: true, "a.txt", "hello"));
        foreach (var folderName in new[] { "fedcba9876543210", $"0123456789abcdef.{Guid.NewGuid():N}.tmp" }) {
            Directory.CreateDirectory(Path.Combine(extractPath, folderName));
            await File.WriteAllTextAsync(Path.Combine(extractPath, folderName, "a.txt"), "other", TestCt);
        }

        Assert.AreEqual("hello", await ReadEntry(new ZipAssetProvider(zip, extractPath), "a.txt"));
        CollectionAssert.AreEqual(new[] { await ZipStamp.ReadAsync(zip, TestCt) },
            Directory.GetDirectories(extractPath).Select(Path.GetFileName).ToArray());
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

    private async Task<string> GetCopyPath(FileAsset zip, string extractPath)
    {
        return Path.Combine(extractPath, await ZipStamp.ReadAsync(zip, TestCt));
    }

    private static void AssertMarked(string copyPath)
    {
        Assert.IsTrue(File.Exists(Path.Combine(copyPath, ".complete")), "The copy has no marker.");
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
