using System.Globalization;
using System.Text;
using VpnHood.AppUi.Common;
using VpnHood.Net.Toolkit.Assets;

namespace VpnHood.AppLogic.Test.Tests;

[TestClass]
[DoNotParallelize] // the language is the process's
public class StringsTest
{
    private sealed class WordsStore : IAssetProvider
    {
        private readonly Dictionary<string, string> _files = new() {
            ["locales/en.json"] = """{ "CONNECT": "Connect" }""",
            ["locales/zh.json"] = """{ "CONNECT": "连接" }""",
            ["locales/index.json"] = """["en", "zh"]"""
        };

        // a file whose next read fails, as over a paired browser's connection that dropped
        public string? FailingPath { get; set; }

        public Task<Stream> OpenReadAsync(string assetPath, CancellationToken cancellationToken)
        {
            if (assetPath == FailingPath) {
                FailingPath = null;
                throw new IOException($"The read of {assetPath} did not come back.");
            }

            return _files.TryGetValue(assetPath, out var text)
                ? Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(text)))
                : throw new AssetNotFoundException(assetPath);
        }
    }

    [TestCleanup]
    public async Task BackToEnglish()
    {
        await Strings.Current.SetCultureAsync(CultureInfo.GetCultureInfo("en"), CancellationToken.None);
    }

    // Android prepares the UI for every activity, and leaving by Back then reopening is a new activity in
    // the same process: nothing asks for the language again, so it must not be lost.
    [TestMethod]
    public async Task A_language_stays_when_a_new_activity_prepares_the_words()
    {
        var store = new WordsStore();
        await Strings.InitAsync(store, CancellationToken.None);
        await Strings.Current.SetCultureAsync(CultureInfo.GetCultureInfo("zh"), CancellationToken.None);
        Assert.AreEqual("连接", Strings.Current.Texts["CONNECT"]);

        await Strings.InitAsync(store, CancellationToken.None);

        Assert.AreEqual("zh", Strings.Current.CultureName);
        Assert.AreEqual("连接", Strings.Current.Texts["CONNECT"]);
    }

    // the language was taken before its words were read, so a read that failed left the old words under the new name,
    // and the UI, which asks again only where the names differ, never loaded them
    [TestMethod]
    public async Task A_language_whose_words_failed_to_load_is_loaded_at_the_next_ask()
    {
        var store = new WordsStore();
        await Strings.InitAsync(store, CancellationToken.None);
        await Strings.Current.SetCultureAsync(CultureInfo.GetCultureInfo("en"), CancellationToken.None);

        store.FailingPath = "locales/zh.json";
        await Assert.ThrowsAsync<IOException>(() =>
            Strings.Current.SetCultureAsync(CultureInfo.GetCultureInfo("zh"), CancellationToken.None));
        Assert.AreEqual("en", Strings.Current.CultureName);

        Assert.IsTrue(await Strings.Current.SetCultureAsync(CultureInfo.GetCultureInfo("zh"), CancellationToken.None));
        Assert.AreEqual("连接", Strings.Current.Texts["CONNECT"]);
    }
}
