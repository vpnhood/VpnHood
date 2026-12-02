using System.Text;
using VpnHood.AppLogic.App.Logging;

namespace VpnHood.AppLogic.Test.Tests;

// The log the API answers: what the desktop daemon's "service log -f" splits (ServiceLogFollower)
[TestClass]
public class AppLogReportTest : TestAppBase
{
    private static string Header(string name)
    {
        var newLine = Environment.NewLine;
        return $"-----------------------{newLine}{name}{newLine}-----------------------{newLine}";
    }

    private async Task<string> Read(AppLogReport report)
    {
        await using var stream = new MemoryStream();
        await report.CopyTo(stream, TestCt);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    [TestMethod]
    public async Task Each_log_comes_under_its_header_with_an_empty_line_between()
    {
        var appLogPath = Path.Combine(TestHelper.WorkingPath, "app.log");
        var serviceLogPath = Path.Combine(TestHelper.WorkingPath, "vpn.log");
        Directory.CreateDirectory(TestHelper.WorkingPath);
        await File.WriteAllTextAsync(appLogPath, "a1\na2", TestCt);
        await File.WriteAllTextAsync(serviceLogPath, "s1\n", TestCt);

        var text = await Read(new AppLogReport(appLogPath, serviceLogPath));

        Assert.AreEqual(
            "\uFEFF" + Header(AppLogReport.AppHeader) + "a1\na2" + Environment.NewLine +
            Header(AppLogReport.VpnServiceHeader) + "s1\n", text);
    }

    [TestMethod]
    public async Task A_log_that_is_not_there_has_no_part()
    {
        var appLogPath = Path.Combine(TestHelper.WorkingPath, "app.log");
        Directory.CreateDirectory(TestHelper.WorkingPath);
        await File.WriteAllTextAsync(appLogPath, "a1\n", TestCt);

        var text = await Read(new AppLogReport(appLogPath, Path.Combine(TestHelper.WorkingPath, "none.log")));

        Assert.AreEqual("\uFEFF" + Header(AppLogReport.AppHeader) + "a1\n", text);
    }
}
