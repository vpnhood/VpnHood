using System.Net;
using Avalonia.Controls;
using Avalonia.VisualTree;
using VpnHood.AppLogic.App.Services.Ads;
using VpnHood.AppLogic.Test;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Common;
using VpnHood.Core.Common.Tokens;
using VpnHood.Test;

namespace VpnHood.AppUi.Test.Tests;

// The connect page of a free location offers the free side first, the plain free time and then a rewarded ad's, both
// in the free look as both are free; then the "or"; then premium.
[TestClass]
public class PromoteViewTest : UiTestBase
{
    [TestMethod]
    [DataRow(60, 180)]
    [DataRow(60, null)]
    [DataRow(null, 180)]
    public Task The_free_rows_share_the_free_look_the_ad_one_second(int? normal, int? normalByRewardedAd)
    {
        return RunUi(async () => {
            // an app that shows no rewarded ad offers no plan for one
            using var accessManager = await TestHelper.CreateAccessManager();
            var app = CreateApp(appOptions => appOptions.AdProviderItems =
                [new AppAdProviderItem { AdProvider = new TestAdProvider(accessManager) }]);
            app.UpdateClientCountry("US");
            var token = CreateToken(new ClientPolicy {
                ClientCountries = ["*"],
                Normal = normal,
                NormalByRewardedAd = normalByRewardedAd,
                PremiumByTrial = 10,
                PremiumByPurchase = true
            });
            var vpnProfile = app.VpnProfileService.ImportAccessKey(token.ToAccessKey());

            var host = await StartUi();
            var page = new PromoteView(host, vpnProfile.VpnProfileId, "*/*", isPremiumLocation: false);
            host.Navigate(page);
            Settle();

            var freeRow = page.FindControl<Button>("FreeRow") ?? throw new InvalidOperationException("No FreeRow.");
            var adRow = page.FindControl<Button>("FreeAdRow") ?? throw new InvalidOperationException("No FreeAdRow.");
            Assert.AreEqual(normal != null, freeRow.IsVisible);
            Assert.AreEqual(normalByRewardedAd != null, adRow.IsVisible);
            // the "or" was missing where the ad's free time was the only free row, so it ran into premium
            Assert.IsTrue(page.FindControl<Grid>("OrRow")?.IsVisible, "No \"or\" before premium.");

            if (normalByRewardedAd == null)
                return;

            // the words said "minutes of free."
            Assert.AreEqual("Watch an ad for 180 minutes of free access.", page.FindControl<TextBlock>("FreeAdDesc")?.Text);
            if (normal == null)
                return;

            Assert.AreEqual(ConnectLook(freeRow), ConnectLook(adRow), "The two free rows' Connect differ.");
            var rows = (Panel?)freeRow.Parent ?? throw new InvalidOperationException("FreeRow has no parent.");
            Assert.IsLessThan(rows.Children.IndexOf(adRow), rows.Children.IndexOf(freeRow),
                "The ad's free time is not after the plain free time.");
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

            Assert.IsTrue(page.FindControl<Button>("FreeAdRow")?.IsVisible, "The page shows the key's old choices.");
            Assert.AreEqual("Free access for 60 minutes.", page.FindControl<TextBlock>("FreeDesc")?.Text);
        });
    }

    // the classes of a row's Connect chip, which give its colour
    private static string ConnectLook(Button row)
    {
        var chip = row.GetVisualDescendants().OfType<Border>().Single(x => x.Classes.Contains("chip"));
        return string.Join(' ', chip.Classes.Where(x => !x.StartsWith(':')).Order());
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
                ServerLocations = ["US", "FR [#premium]"]
            }
        };
    }
}
