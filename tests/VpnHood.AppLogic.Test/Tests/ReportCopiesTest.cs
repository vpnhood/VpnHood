using VpnHood.AppLogic.App.Android;

namespace VpnHood.AppLogic.Test.Tests;

// The Android app's shared reports (ReportCopies, ReportFileProvider): a share was the one file of its name, so a
// recipient that opened it after a second share of that name read the second report.
[TestClass]
public class ReportCopiesTest : TestAppBase
{
    [TestMethod]
    public async Task A_late_read_of_the_first_of_two_same_named_shares_reads_the_first_report()
    {
        var reportsPath = CreateReportsFolder();
        var first = await ReportCopies.Save(reportsPath, "report.txt", "first"u8.ToArray(), TestCt);
        var second = await ReportCopies.Save(reportsPath, "report.txt", "second"u8.ToArray(), TestCt);

        Assert.AreNotEqual(first, second);
        Assert.AreEqual("first", await File.ReadAllTextAsync(Find(reportsPath, first), TestCt));
        Assert.AreEqual("second", await File.ReadAllTextAsync(Find(reportsPath, second), TestCt));

        // the copy keeps the report's name, which the share sheet shows
        Assert.AreEqual("report.txt", Path.GetFileName(Find(reportsPath, first)));
    }

    [TestMethod]
    public async Task An_address_finds_nothing_but_a_copy_in_the_reports_folder()
    {
        var reportsPath = CreateReportsFolder();
        var copy = await ReportCopies.Save(reportsPath, "report.txt", "report"u8.ToArray(), TestCt);
        var copyName = copy.Split('/')[0];
        await File.WriteAllTextAsync(Path.Combine(reportsPath, "..", "outside.txt"), "outside", TestCt);

        Assert.IsNull(ReportCopies.Find(reportsPath, ["report.txt"]), "a name alone");
        Assert.IsNull(ReportCopies.Find(reportsPath, [copyName, "other.txt"]), "a file the copy has not");
        Assert.IsNull(ReportCopies.Find(reportsPath, ["..", "outside.txt"]), "a parent for a copy");
        Assert.IsNull(ReportCopies.Find(reportsPath, [copyName, ".."]), "a parent for a file");
        Assert.IsNull(ReportCopies.Find(reportsPath, ["not-a-copy", "report.txt"]), "a folder no copy makes");
        Assert.IsNull(ReportCopies.Find(reportsPath, [copyName, "report.txt", "x"]), "a path too long");
        await Assert.ThrowsExactlyAsync<ArgumentException>(() =>
            ReportCopies.Save(reportsPath, Path.Combine("..", "report.txt"), [], TestCt));
    }

    private static string Find(string reportsPath, string copyPath)
    {
        return ReportCopies.Find(reportsPath, copyPath.Split('/')) ??
               throw new AssertFailedException($"No copy found for {copyPath}.");
    }

    private string CreateReportsFolder()
    {
        return Directory.CreateDirectory(Path.Combine(TestHelper.WorkingPath, "reports")).FullName;
    }
}
