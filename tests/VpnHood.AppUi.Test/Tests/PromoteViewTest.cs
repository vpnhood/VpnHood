using System.Globalization;
using System.Net;
using Avalonia.Controls;
using Avalonia.VisualTree;
using VpnHood.AppLogic.App.Services.Ads;
using VpnHood.AppLogic.Test;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.AppUi.Avalonia.Classic.Controls;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Common;
using VpnHood.Core.Common.Tokens;
using VpnHood.Test;

namespace VpnHood.AppUi.Test.Tests;

// The connect page of a location whose policy asks: the free side first, then the "or", then premium. A row says how
// long its plan gives, over what the plan takes.
[TestClass]
public class PromoteViewTest : UiTestBase
{
    [TestMethod]
    [DataRow(60, 180, "60 minutes|180 minutes, Watch an ad")]
    [DataRow(60, null, "60 minutes")]
    [DataRow(null, 180, "180 minutes, Watch an ad")]
    [DataRow(0, 0, "No time limit|No time limit, Watch an ad")]
    public Task The_free_side_comes_first_and_in_its_own_look(int? normal, int? normalByRewardedAd, string freeRows)
    {
        return RunUi(async () => {
            var page = await ShowPage("*/*", isPremiumLocation: false, new ClientPolicy {
                ClientCountries = ["*"],
                Normal = normal,
                NormalByRewardedAd = normalByRewardedAd,
                PremiumByTrial = 10,
                PremiumByCode = true
            });

            Assert.AreEqual(freeRows, RowsOf(page, "FreeRows"));
            Assert.AreEqual("10 minutes, Try Premium|No time limit, Go Premium", RowsOf(page, "PremiumRows"));
            // the "or" was missing where the ad's free time was the only free row, so it ran into premium
            Assert.IsTrue(page.FindControl<Panel>("OrPart")?.IsVisible, "No \"or\" before premium.");

            var freeLook = LooksOf(page, "FreeRows").Distinct().Single();
            var premiumLook = LooksOf(page, "PremiumRows").Distinct().Single();
            Assert.AreNotEqual(premiumLook, freeLook, "Free and premium look the same.");
        });
    }

    // from the list of premium locations, or by a key with no premium to offer
    [TestMethod]
    [DataRow("FR/Paris", true, 60, true, "PremiumSide", "FreeSide")]
    [DataRow("US/California", false, 60, false, "FreeSide", "PremiumSide")]
    public Task One_side_alone_has_no_or(string serverLocation, bool isPremiumLocation, int normal,
        bool premiumByCode, string shown, string hidden)
    {
        return RunUi(async () => {
            var page = await ShowPage(serverLocation, isPremiumLocation, new ClientPolicy {
                ClientCountries = ["*"],
                Normal = normal,
                NormalByRewardedAd = 180,
                PremiumByCode = premiumByCode
            });

            Assert.IsTrue(page.FindControl<Panel>(shown)?.IsVisible);
            Assert.IsFalse(page.FindControl<Panel>(hidden)?.IsVisible);
            Assert.IsFalse(page.FindControl<Panel>("OrPart")?.IsVisible, "An \"or\" beside one side alone.");
        });
    }

    [TestMethod]
    [DataRow("FR/Paris", true, "France")]
    [DataRow("*/*", false, null)]
    public Task The_page_names_the_location_but_the_automatic_one(string serverLocation, bool isPremiumLocation,
        string? name)
    {
        return RunUi(async () => {
            var page = await ShowPage(serverLocation, isPremiumLocation, CreatePolicy());

            Assert.AreEqual(name != null, page.FindControl<Panel>("LocationLine")?.IsVisible);
            Assert.AreEqual(name, page.FindControl<TextBlock>("LocationText")?.Text);
        });
    }

    // a TV showed the free rows alone, premium below its screen
    [TestMethod]
    [DataRow(960, 540, true, true)]
    [DataRow(360, 740, false, true)]
    [DataRow(360, 640, false, false)]
    public Task The_page_fits_its_screen(int width, int height, bool isBeside, bool hasPicture)
    {
        return RunUi(async () => {
            var page = await ShowPage("*/*", isPremiumLocation: false, CreatePolicy());
            var window = TopLevel.GetTopLevel(page) as Window ?? throw new InvalidOperationException("The page is in no window.");
            window.Width = width;
            window.Height = height;

            var free = page.FindControl<Panel>("FreeSide") ?? throw new InvalidOperationException("No FreeSide.");
            var premium = page.FindControl<Panel>("PremiumSide") ?? throw new InvalidOperationException("No PremiumSide.");
            var picture = page.FindControl<Image>("PromoImage") ?? throw new InvalidOperationException("No PromoImage.");
            await SettleUntil(() => (int)page.Bounds.Width == width && free.Bounds.Top.Equals(premium.Bounds.Top) == isBeside,
                isBeside ? "The sides are not beside each other." : "The sides are not one over the other.");
            Assert.AreEqual(hasPicture, picture.IsVisible);

            var scroller = page.GetVisualDescendants().OfType<ScrollViewer>().First();
            Assert.IsLessThanOrEqualTo(scroller.Viewport.Height, scroller.Extent.Height, "The rows need scrolling.");
        });
    }

    // in Persian the upgrade's button was a third narrower than the others
    [TestMethod]
    public Task The_buttons_are_of_one_width()
    {
        return RunUi(async () => {
            var page = await ShowPage("*/*", isPremiumLocation: false, CreatePolicy(), cultureName: "fa");

            var chips = FindRows(page, "FreeRows").Concat(FindRows(page, "PremiumRows")).Select(FindChip).ToArray();
            Assert.HasCount(4, chips);
            var texts = chips.Select(x => ((TextBlock?)x.Child)?.Text).Distinct();
            Assert.AreEqual("وصل کن|ارتقا", string.Join('|', texts));
            Assert.HasCount(1, chips.Select(x => x.Bounds.Width).Distinct().ToArray());

            // the words are the process's, and the tests after this one read them in English
            await Strings.Current.SetCultureAsync(CultureInfo.GetCultureInfo("en"), TestCt);
        });
    }

    // a key the server sent changed the choices, and the page showed the old ones until the app restarted
    [TestMethod]
    public Task The_page_shows_a_key_s_new_choices_without_a_restart()
    {
        return RunUi(async () => {
            using var accessManager = await TestHelper.CreateAccessManager();
            var app = CreateApp(appOptions => appOptions.AdProviderItems =
                [new AppAdProviderItem { AdProvider = new TestAdProvider(accessManager) }]);
            app.UpdateClientCountry("US");
            var token = CreateToken(new ClientPolicy {
                ClientCountries = ["*"], Normal = 0, PremiumByRewardedAd = 60, PremiumByTrial = 10, PremiumByPurchase = true
            });
            var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
            var host = await StartUi();

            // the key again, as the server sends it, with the new policy; then the state, as the UI's clock reads it
            token.ClientPolicies = [new ClientPolicy {
                ClientCountries = ["*"], Normal = 60, NormalByRewardedAd = 180, PremiumByTrial = 10, PremiumByPurchase = true
            }];
            app.VpnProfileService.ImportAccessKey(token.ToAccessKey());
            await VhApp.ReloadState(TestCt);

            var page = new PromoteView(host, vpnProfile.VpnProfileId, "*/*", isPremiumLocation: false);
            host.Navigate(page);
            Settle();

            Assert.AreEqual("60 minutes|180 minutes, Watch an ad", RowsOf(page, "FreeRows"), "The page shows the key's old choices.");
        });
    }

    // the page of a location, on an app that has a key of this policy
    private async Task<PromoteView> ShowPage(string serverLocation, bool isPremiumLocation, ClientPolicy clientPolicy,
        string cultureName = "en")
    {
        // an app that shows no rewarded ad offers no plan for one
        using var accessManager = await TestHelper.CreateAccessManager();
        var app = CreateApp(appOptions => appOptions.AdProviderItems =
            [new AppAdProviderItem { AdProvider = new TestAdProvider(accessManager) }]);
        app.UpdateClientCountry("US");
        app.UserSettings.CultureCode = cultureName;
        var vpnProfile = app.VpnProfileService.ImportAccessKey(CreateToken(clientPolicy).ToAccessKey());

        var host = await StartUi();
        await SettleUntil(() => Strings.Current.CultureName == cultureName, $"The words are not in {cultureName}.");
        var page = new PromoteView(host, vpnProfile.VpnProfileId, serverLocation, isPremiumLocation);
        host.Navigate(page);
        Settle();
        return page;
    }

    private static ClientPolicy CreatePolicy()
    {
        return new ClientPolicy {
            ClientCountries = ["*"],
            Normal = 60,
            NormalByRewardedAd = 180,
            PremiumByTrial = 10,
            PremiumByCode = true
        };
    }

    // a side's rows as "60 minutes|180 minutes, Watch an ad"
    private static string RowsOf(PromoteView page, string rows)
    {
        return string.Join('|', FindRows(page, rows).Select(row => string.Join(", ",
            new[] { "TitleText", "DescriptionText" }
                .Select(x => row.FindControl<TextBlock>(x))
                .Where(x => x is { IsVisible: true })
                .Select(x => x?.Text))));
    }

    // the classes of each row's chip, which give its colour
    private static IEnumerable<string> LooksOf(PromoteView page, string rows)
    {
        return FindRows(page, rows).Select(row =>
            string.Join(' ', FindChip(row).Classes.Where(x => !x.StartsWith(':')).Order()));
    }

    private static Border FindChip(PromoteRow row)
    {
        return row.FindControl<Border>("Chip") ?? throw new InvalidOperationException("No Chip.");
    }

    private static IEnumerable<PromoteRow> FindRows(PromoteView page, string rows)
    {
        return page.FindControl<Panel>(rows)?.Children.OfType<PromoteRow>()
               ?? throw new InvalidOperationException($"No {rows}.");
    }

    private static Token CreateToken(ClientPolicy clientPolicy)
    {
        var randomId = Guid.NewGuid();
        return new Token {
            Name = "Test Server",
            IssuedAt = DateTime.UtcNow,
            SupportId = "1",
            TokenId = randomId.ToString(),
            Secret = randomId.ToByteArray(),
            IsPublic = true,
            ClientPolicies = [clientPolicy],
            ServerToken = new ServerToken {
                HostEndPoints = [IPEndPoint.Parse("127.0.0.1:443")],
                CertificateHash = randomId.ToByteArray(),
                HostName = randomId.ToString(),
                HostPort = 443,
                Secret = randomId.ToByteArray(),
                CreatedTime = DateTime.UtcNow,
                IsValidHostName = false,
                ServerLocations = ["US/California", "FR/Paris [#premium]"]
            }
        };
    }
}
