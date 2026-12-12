using VpnHood.AppUi.Common;
using VpnHood.AppUi.Test.Providers;

namespace VpnHood.AppUi.Test.Tests;

// An access key's file the system opens the app with, as iOS hands it over (MainViewModel.ImportAccessKeyFile): a head
// that takes no keys opened and read the file before it said it takes none.
[TestClass]
public class AccessKeyFileTest : UiTestBase
{
    [TestMethod]
    public Task A_head_that_takes_no_keys_opens_no_keys_file()
    {
        return RunUi(async () => {
            CreateApp(x => x.IsAddAccessKeySupported = false);
            var host = await StartUi();
            var file = CountingStorageFile.Create("vh:a-key");

            await host.ViewModel.ImportAccessKeyFile(file.File, TestCt);
            Settle();

            Assert.AreEqual(0, file.OpenCount, "the file was opened");
            Assert.AreEqual(Strings.Current.MsgUnsupportedContent, host.SnackbarText.Text);
        });
    }

    [TestMethod]
    public Task A_head_that_takes_keys_reads_a_keys_file()
    {
        return RunUi(async () => {
            CreateApp();
            var host = await StartUi();
            var file = CountingStorageFile.Create("vh:a-key");

            await host.ViewModel.ImportAccessKeyFile(file.File, TestCt);
            Settle();

            Assert.AreEqual(1, file.OpenCount);
        });
    }
}
