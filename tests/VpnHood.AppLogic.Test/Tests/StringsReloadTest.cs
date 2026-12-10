using System.Globalization;
using System.Text;
using VpnHood.AppUi.Common;
using VpnHood.Net.Toolkit.Assets;

namespace VpnHood.AppLogic.Test.Tests;

// The UI's words loaded again for two asks at once, a source added and a language set, which end in either order
[TestClass]
[DoNotParallelize] // the language is the process's
public class StringsReloadTest
{
    // the UI's words in English and Persian, whose English file waits for the test's word while held
    private sealed class HeldEnglishStore : IAssetProvider
    {
        private readonly Dictionary<string, string> _files = new() {
            ["locales/en.json"] = """{ "Connect": "Connect" }""",
            ["locales/fa.json"] = """{ "Connect": "اتصال" }""",
            ["locales/index.json"] = """["en", "fa"]""",
            ["countries/en.json"] = """{ "DE": "Germany" }""",
            ["countries/fa.json"] = """{ "DE": "آلمان" }"""
        };

        private readonly TaskCompletionSource _englishHeld = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task EnglishHeld => _englishHeld.Task;
        public TaskCompletionSource EnglishGate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public bool IsEnglishHeld { get; set; }

        public async Task<Stream> OpenReadAsync(string assetPath, CancellationToken cancellationToken)
        {
            if (IsEnglishHeld && assetPath == "locales/en.json") {
                _englishHeld.TrySetResult();
                await EnglishGate.Task.WaitAsync(cancellationToken);
            }

            return _files.TryGetValue(assetPath, out var text)
                ? new MemoryStream(Encoding.UTF8.GetBytes(text))
                : throw new AssetNotFoundException(assetPath);
        }
    }

    // A head's own word, in Persian alone, under a key of its own and with no language of its own: a source stays for the
    // process's other tests
    private sealed class PersianSource : IStringSource
    {
        public IReadOnlyList<string> Cultures => [];

        public IReadOnlyDictionary<string, string>? Load(string cultureName) =>
            cultureName == "fa" ? new Dictionary<string, string> { ["StringsReloadTestWord"] = "پایان" } : null;
    }

    [TestCleanup]
    public async Task BackToEnglish()
    {
        await Strings.Current.SetCultureAsync(CultureInfo.GetCultureInfo("en"), CancellationToken.None);
    }

    // A source added loaded the language shown as it began, and where that load ended after a language set meanwhile,
    // the words went back to the older language
    [TestMethod]
    public async Task A_source_added_as_the_language_is_set_leaves_the_language_set()
    {
        var store = new HeldEnglishStore();
        await Strings.InitAsync(store, CancellationToken.None);
        await Strings.Current.SetCultureAsync(CultureInfo.GetCultureInfo("en"), CancellationToken.None);

        // the source's reload of English is held; Persian is set meanwhile, then English comes
        store.IsEnglishHeld = true;
        var addSource = Strings.AddSourceAsync(new PersianSource(), CancellationToken.None);
        Task<bool> setCulture;
        try {
            await store.EnglishHeld.WaitAsync(TimeSpan.FromSeconds(10));
            setCulture = Strings.Current.SetCultureAsync(CultureInfo.GetCultureInfo("fa"), CancellationToken.None);
        }
        finally {
            store.EnglishGate.TrySetResult();
        }

        await addSource;
        await setCulture;
        Assert.AreEqual("fa", Strings.Current.CultureName);
        Assert.AreEqual("اتصال", Strings.Current.Texts["Connect"]);
        Assert.AreEqual("پایان", Strings.Current.Texts["StringsReloadTestWord"], "The source's word was not taken.");
        Assert.AreEqual("آلمان", CountryNames.Get("DE"), "The country names stayed in the older language.");
    }
}
