using Avalonia.Controls;
using Avalonia.Media;
using VpnHood.AppUi.Avalonia.Classic.Styles;
using VpnHood.AppUi.Test.Providers;

namespace VpnHood.AppUi.Test.Tests;

// The look the UI draws with: one of its own two, or a product's, which is one of them in other colours.
[TestClass]
public class AppThemeTest : UiTestBase
{
    private const string OwnLookPath = "themes/fox/manifest.json";

    [TestCleanup]
    public Task RestoreLook()
    {
        // the UI is one for the process, and so is its look
        return AppTheme.PrepareAsync(new TextAssetProvider("", ""), uiTheme: null, CancellationToken.None);
    }

    [TestMethod]
    public Task A_look_of_the_UI_is_itself()
    {
        return RunUi(async () => {
            var assets = new TextAssetProvider(OwnLookPath, "");
            await AppTheme.PrepareAsync(assets, "blue", TestCt);
            Assert.AreEqual("blue", AppTheme.BaseName);
            Assert.IsNull(AppTheme.CreateOverride());

            await AppTheme.PrepareAsync(assets, "violet", TestCt);
            Assert.AreEqual("violet", AppTheme.BaseName);
            Assert.IsInstanceOfType<VioletTheme>(AppTheme.CreateOverride());
        });
    }

    [TestMethod]
    public Task A_products_look_draws_its_base_in_its_own_tones()
    {
        return RunUi(async () => {
            await AppTheme.PrepareAsync(new TextAssetProvider(OwnLookPath,
                """
                {
                  "schemaVersion": 1,
                  "basedOn": "blue",
                  "tones": { "Blue100": "#10b981", "Blue200": "#0b5d3b", "NoSuchTone": "#000000" },
                  "colors": { "windowBackground": "#0b5d3b" }
                }
                """), "fox", TestCt);

            Assert.AreEqual("blue", AppTheme.BaseName);
            var blue = new BlueTheme();
            var look = AppTheme.CreateOverride() ?? throw new InvalidOperationException("The product's look was not read.");

            // a tone, the same tone at an opacity of its own, a gradient that has it, and the key that names that gradient's
            Assert.AreEqual(Color.Parse("#10b981"), ColorOf(look, "RateIconBrush"));
            Assert.AreEqual(Color.Parse("#2910b981"), ColorOf(look, "RateIconTonalBrush"));
            Assert.AreEqual(Color.Parse("#0b5d3b"), GradientOf(look, "HomeBgBrush")[0].Color);
            Assert.AreEqual(GradientOf(blue, "HomeBgBrush")[1].Color, GradientOf(look, "HomeBgBrush")[1].Color);
            Assert.AreEqual(Color.Parse("#10b981"), GradientOf(look, "BtnMainBrush")[0].Color);

            // what is no tone of the product's stays the base's
            Assert.AreEqual(ColorOf(blue, "ErrorBrush"), ColorOf(look, "ErrorBrush"));
            Assert.AreEqual(ColorOf(blue, "HomeConfigBtnBgBrush"), ColorOf(look, "HomeConfigBtnBgBrush"));
        });
    }

    // the kinds are read as a view is made; a look that says nothing of them is laid out as the UI's own are
    [TestMethod]
    [DataRow("", HomeKind.Classic, SettingsKind.Rows, MenuKind.Drawer)]
    [DataRow(", \"home\": \"map\"", HomeKind.Map, SettingsKind.Rows, MenuKind.Drawer)]
    [DataRow(", \"home\": \"Globe\", \"settings\": \"drawer\", \"menu\": \"bottom\"", HomeKind.Globe, SettingsKind.Drawer, MenuKind.Bottom)]
    public Task A_products_look_names_its_layout(string layout, HomeKind home, SettingsKind settings, MenuKind menu)
    {
        return RunUi(async () => {
            var manifest = $$"""{ "basedOn": "violet", "tones": {}{{layout}} }""";
            await AppTheme.PrepareAsync(new TextAssetProvider(OwnLookPath, manifest), "fox", TestCt);
            Assert.AreEqual("violet", AppTheme.BaseName);
            Assert.AreEqual(home, AppTheme.Home);
            Assert.AreEqual(settings, AppTheme.Settings);
            Assert.AreEqual(menu, AppTheme.Menu);
        });
    }

    [TestMethod]
    [DataRow("nothing.json", "{}")]
    [DataRow(OwnLookPath, "{")]
    [DataRow(OwnLookPath, "{ \"tones\": {} }")]
    [DataRow(OwnLookPath, "{ \"basedOn\": \"green\", \"tones\": {} }")]
    [DataRow(OwnLookPath, "{ \"basedOn\": \"violet\", \"tones\": { \"Purple500\": \"no color\" } }")]
    [DataRow(OwnLookPath, "{ \"basedOn\": \"violet\", \"tones\": {}, \"home\": \"map\", \"menu\": \"top\" }")]
    [DataRow(OwnLookPath, "{ \"basedOn\": \"violet\", \"tones\": {}, \"home\": \"1\" }")]
    public Task A_look_that_cant_be_read_leaves_the_app_in_blue(string path, string manifest)
    {
        return RunUi(async () => {
            await AppTheme.PrepareAsync(new TextAssetProvider(path, manifest), "fox", TestCt);
            Assert.AreEqual("blue", AppTheme.BaseName);
            Assert.IsNull(AppTheme.CreateOverride());
            Assert.AreEqual(HomeKind.Classic, AppTheme.Home);
        });
    }

    private static Color ColorOf(ResourceDictionary look, string key)
    {
        return Get<ISolidColorBrush>(look, key).Color;
    }

    private static IReadOnlyList<IGradientStop> GradientOf(ResourceDictionary look, string key)
    {
        return Get<IGradientBrush>(look, key).GradientStops;
    }

    private static T Get<T>(ResourceDictionary look, string key) where T : class
    {
        return look.TryGetResource(key, theme: null, out var value) && value is T brush
            ? brush
            : throw new InvalidOperationException($"The look has no {typeof(T).Name} of the name {key}.");
    }
}
