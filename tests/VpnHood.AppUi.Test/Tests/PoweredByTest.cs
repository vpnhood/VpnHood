using Avalonia.Controls;
using Avalonia.VisualTree;
using VpnHood.AppUi.Avalonia.Classic.Views;

namespace VpnHood.AppUi.Test.Tests;

// The menu's Powered by: the engine's name, which opens its page, or a product's own words, which lead nowhere. The Credits
// page names the engine with either, as its license asks, and only an app that hides the credit leaves it out.
[TestClass]
public class PoweredByTest : UiTestBase
{
    [TestMethod]
    [DataRow(true, null, "VpnHood! ENGINE")]
    [DataRow(true, "Blue Fox LLC", "Blue Fox LLC")]
    [DataRow(false, "Blue Fox LLC", null)]
    public Task The_menu_shows_the_engine_or_the_products_own_words(bool isShown, string? text, string? expected)
    {
        return RunUi(async () => {
            CreateApp(appOptions => {
                appOptions.ShowPoweredBy = isShown;
                appOptions.PoweredByText = text;
            });

            var host = await StartUi();
            host.OpenDrawer();
            Settle();

            var drawer = host.GetVisualDescendants().OfType<DrawerView>().Single();
            var item = Get<Button>(drawer, "PoweredByItem");
            Assert.AreEqual(isShown, item.IsVisible);
            Assert.AreEqual(isShown, Get<Control>(new CreditsView(host), "EngineCard").IsVisible);
            if (expected == null)
                return;

            Assert.AreEqual(expected, Get<TextBlock>(drawer, "PoweredByName").Text);
            Assert.AreEqual(text == null, Get<TextBlock>(drawer, "PoweredByLinkMark").IsVisible, "The link's mark.");
            Assert.AreEqual(text == null, item.IsHitTestVisible, "It takes a press.");
            Assert.AreEqual(text == null, item.Focusable, "It takes a remote's focus.");
        });
    }

    private static T Get<T>(Control parent, string name) where T : Control
    {
        return parent.FindControl<T>(name) ?? throw new InvalidOperationException($"There is no {name}.");
    }
}
