using System.Net;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.App;
using VpnHood.AppLogic.Test;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;
using VpnHood.Core.Common.Tokens;
using ConnectPlanId = VpnHood.AppLogic.Api.App.ConnectPlanId;

namespace VpnHood.AppUi.Test.Tests;

// Try Premium fails, and its dialog's Diagnose tries premium again, where it tested the free connection.
[TestClass]
public class DiagnoseTest : UiTestBase
{
    [TestMethod]
    public Task Diagnose_after_a_failed_trial_repeats_the_trial()
    {
        return RunUi(async () => {
            // an expired key, as its refusal offers no diagnosis but after a trial
            using var accessManager = await TestHelper.CreateAccessManager();
            await using var server = await TestHelper.CreateServer(accessManager);
            var app = CreateApp();
            var token = await TestHelper.CreateAccessToken(server, expirationTime: DateTime.UtcNow.AddDays(-1));
            var vpnProfileId = ImportWithPolicy(app, token);
            var host = await StartUi();

            await host.ViewModel.Connect(
                new ConnectRequest(vpnProfileId, null, IsPremium: true, ConnectPlanId.PremiumByTrial), TestCt);

            var dialog = await WaitForErrorDialog(host);
            Assert.IsTrue(app.State.HasPremiumTrialFailed);
            Assert.IsTrue(IsShown(dialog, "DiagnoseButton"), "The failed trial offers no Diagnose.");
            Assert.IsFalse(IsShown(dialog, "TryPremiumButton"));

            // it fails at once with the same words, which the UI took for the error it had shown, and showed nothing.
            // One answer is enough for the check before the connect, whatever this machine's network
            app.Diagnoser.TestPingIpAddresses = [IPAddress.Loopback];
            Press(dialog, "DiagnoseButton");
            var diagnoseDialog = await WaitForErrorDialog(host, notThis: dialog);
            Assert.IsTrue(app.State.HasPremiumTrialFailed, "Diagnose tested another plan than the trial.");
            Assert.IsFalse(IsShown(diagnoseDialog, "DiagnoseButton"), "The diagnosis offers itself.");
        });
    }

    private static Guid ImportWithPolicy(VpnHoodApp app, Token token)
    {
        app.UpdateClientCountry("US");
        token.IsPublic = true;
        token.ServerToken.ServerLocations = ["US/California", "FR/Paris [#premium]"];
        token.ClientPolicies = [new ClientPolicy { ClientCountries = ["*"], Normal = 0, PremiumByTrial = 10 }];
        return app.VpnProfileService.ImportAccessKey(token.ToAccessKey()).VpnProfileId;
    }

    private async Task<ErrorDialog> WaitForErrorDialog(MainView host, ErrorDialog? notThis = null)
    {
        await SettleUntil(() => FindErrorDialog(host) is { } found && found != notThis, "No error dialog.");
        return FindErrorDialog(host) ?? throw new InvalidOperationException("The error dialog has gone.");
    }

    private static ErrorDialog? FindErrorDialog(MainView host)
    {
        return host.GetVisualDescendants().OfType<ErrorDialog>().LastOrDefault();
    }

    private static bool IsShown(ErrorDialog dialog, string name)
    {
        return dialog.FindControl<Button>(name)?.IsVisible ?? throw new InvalidOperationException($"No {name}.");
    }

    private static void Press(ErrorDialog dialog, string name)
    {
        dialog.FindControl<Button>(name)?.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
