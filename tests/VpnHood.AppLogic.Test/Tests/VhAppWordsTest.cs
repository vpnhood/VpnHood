using System.Globalization;
using System.Reflection;
using System.Text;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.App;
using VpnHood.AppUi.Common;
using VpnHood.Net.Toolkit.Assets;

namespace VpnHood.AppLogic.Test.Tests;

// The app's own text, as Android's VPN notification, is in the UI's words: the UI sends them again whenever they
// change, and a send the app did not take is sent again, as the words may not change again.
[TestClass]
[DoNotParallelize] // VhApp, and the words with it, are the process's
public class VhAppWordsTest : TestAppBase
{
    private sealed class WordsStore : IAssetProvider
    {
        private readonly Dictionary<string, string> _files = new() {
            ["locales/en.json"] = """{ "CONNECT": "Connect" }""",
            ["locales/fa.json"] = """{ "CONNECT": "اتصال" }""",
            ["locales/index.json"] = """["en", "fa"]"""
        };

        public Task<Stream> OpenReadAsync(string assetPath, CancellationToken cancellationToken)
        {
            return _files.TryGetValue(assetPath, out var text)
                ? Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(text)))
                : throw new AssetNotFoundException(assetPath);
        }
    }

    // an app's own word for the language shown, laid over the store's while active; inactive, it gives none, as the
    // words keep every source added
    private sealed class OwnWordsSource : IStringSource
    {
        public bool IsActive { get; set; }
        public IReadOnlyList<string> Cultures => IsActive ? ["en"] : [];

        public IReadOnlyDictionary<string, string>? Load(string cultureName)
        {
            return IsActive && cultureName == "en" ? new Dictionary<string, string> { ["CONNECT"] = "Go" } : null;
        }
    }

    // the app's API, but for a configure that fails while asked to; it keeps the words of the last one that went through
    public class ConfigureAppApi : DispatchProxy
    {
        private IAppApi? _target;
        public bool IsConfigureFailing { get; set; }
        public IReadOnlyDictionary<string, string>? AppWords { get; private set; }
        public int FailedConfigureCount { get; private set; }

        public static ConfigureAppApi Create(IAppApi target)
        {
            var proxy = (ConfigureAppApi)(object)Create<IAppApi, ConfigureAppApi>();
            proxy._target = target;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            ArgumentNullException.ThrowIfNull(targetMethod);
            if (targetMethod.Name == nameof(IAppApi.Configure)) {
                if (IsConfigureFailing) {
                    FailedConfigureCount++;
                    return Task.FromException<AppInfo>(new HttpRequestException("The words did not reach the app."));
                }

                AppWords = (args?[0] as ConfigParams)?.Strings;
            }

            try {
                return targetMethod.Invoke(_target, args);
            }
            catch (TargetInvocationException ex) when (ex.InnerException != null) {
                throw ex.InnerException;
            }
        }
    }

    // the UI on the app, configured, in English
    private async Task<ConfigureAppApi> StartUi(VpnHoodApp app)
    {
        await Strings.InitAsync(new WordsStore(), TestCt);

        // by way of another language, as the one shown keeps its words, which may be another test's
        await Strings.Current.SetCultureAsync(CultureInfo.GetCultureInfo("fa"), TestCt);
        await Strings.Current.SetCultureAsync(CultureInfo.GetCultureInfo("en"), TestCt);
        var api = app.Api;
        var appApi = ConfigureAppApi.Create(api.App);
        await VhApp.Init(new VpnHoodApi((IAppApi)appApi, api.VpnProfiles, api.Account, api.Billing, api.Intents,
            api.ProxyEndPoints, api.Starlink), TestCt);
        await VhApp.Configure(["en", "fa"], TestCt);
        return appApi;
    }

    [TestCleanup]
    public async Task BackToEnglish()
    {
        await Strings.Current.SetCultureAsync(CultureInfo.GetCultureInfo("en"), CancellationToken.None);
    }

    // the words were marked sent before the app took them, so a send that failed was not tried again until the
    // language changed once more, and the app spoke the old language
    [TestMethod]
    public async Task Words_the_app_did_not_take_are_sent_again_at_a_later_state()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var appApi = await StartUi(app);
        var retryDelay = VhApp.WordsRetryDelay;
        VhApp.WordsRetryDelay = TimeSpan.Zero;
        try {
            // the person picks Persian, and its send is lost
            appApi.IsConfigureFailing = true;
            await Strings.Current.SetCultureAsync(CultureInfo.GetCultureInfo("fa"), TestCt);
            await AssertEqualsWait(1, () => appApi.FailedConfigureCount);
            Assert.AreEqual("Connect", appApi.AppWords?["CONNECT"]);

            appApi.IsConfigureFailing = false;
            await VhApp.ReloadState(TestCt);
            await AssertEqualsWait("اتصال", () => appApi.AppWords?["CONNECT"]);
        }
        finally {
            VhApp.WordsRetryDelay = retryDelay;
        }
    }

    // a source laid over the words of the language shown changes them with no change of language, which the sending,
    // by the language's name, took for none
    [TestMethod]
    public async Task Words_a_source_changes_in_the_language_shown_reach_the_app()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var appApi = await StartUi(app);
        var source = new OwnWordsSource { IsActive = true };
        try {
            await Strings.AddSourceAsync(source, TestCt);
            await AssertEqualsWait("Go", () => appApi.AppWords?["CONNECT"]);
        }
        finally {
            // the store's words again, for the tests after this one: the words keep every source added
            source.IsActive = false;
            await Strings.AddSourceAsync(new OwnWordsSource(), CancellationToken.None);
        }
    }
}
