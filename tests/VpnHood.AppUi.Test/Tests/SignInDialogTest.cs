using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.App.Utils;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.AppUi.Avalonia.Classic.Controls;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;
using VpnHood.AppUi.Common;
using VpnHood.AppUi.Test.Providers;

namespace VpnHood.AppUi.Test.Tests;

// The sign-in's dialog over the one list of ways to sign in: the build's own at once, and what the account website adds, as the
// providers that only its page has; and the way through the browser and back
[TestClass]
public class SignInDialogTest : UiTestBase
{
    private static readonly Uri SignUpUrl = new("https://shop.example/signin/account/sign-up");
    private readonly TestAccountProvider _accountProvider = new() { Account = new Account { UserId = Guid.Empty.ToString() } };

    private TestAuthenticationProvider Provider => _accountProvider.TestAuthenticationProvider;

    // Each brand of the list has one button, whoever signs the person in, and is asked for by its own name. The page's other ways
    // are behind its own link
    [TestMethod]
    [DataRow(false, "apple,google")]
    [DataRow(true, "google,apple")]
    public Task Each_provider_of_the_list_has_one_button(bool hasGoogle, string expectedProviderIds)
    {
        return RunUi(async () => {
            var host = await StartSignIn(CreateMethods(hasGoogle), hasGoogle);
            var dialog = await OpenDialog(host);
            await SettleUntil(() => dialog.WebOptions.IsVisible, "The page's ways are not offered.");

            // beside the build's own, or beneath the form
            var buttons = dialog.GetVisualDescendants().OfType<SignInProviderButton>().Where(x => x.IsEffectivelyVisible).ToArray();
            Assert.AreEqual(expectedProviderIds, string.Join(',', buttons.Select(x => x.ProviderId)));
            Assert.AreEqual(hasGoogle, dialog.StartStep.IsVisible);

            Click(buttons.Single(x => x.ProviderId == AuthProviders.Apple));
            await SettleUntil(() => Provider.SignInCalls.Count > 0, "The button asks for no sign-in.");
            Assert.AreEqual(AuthProviders.Apple, Provider.SignInCalls[0].ProviderId);
        });
    }

    // Where the words run from the right the button turns with them, and its brand's mark does not: Google and Apple forbid it
    [TestMethod]
    public Task A_brands_mark_is_never_mirrored()
    {
        return RunUi(async () => {
            var host = await StartSignIn(CreateMethods(), cultureCode: "fa");
            var dialog = await OpenDialog(host);
            await SettleUntil(() => dialog.FormProviders.IsVisible, "The providers are not offered.");

            var button = dialog.GetVisualDescendants().OfType<SignInProviderButton>().First();
            Assert.AreEqual(FlowDirection.RightToLeft, button.FlowDirection);
            var mark = button.GetVisualDescendants().OfType<Canvas>().Single();
            var window = TopLevel.GetTopLevel(mark) ?? throw new InvalidOperationException("The button is not shown.");
            Assert.IsTrue(mark.TransformToVisual(window) is { M11: > 0 }, "The mark is mirrored.");
        });
    }

    // On a phone the app shows the page and waits for it, with the dialog behind it, so whatever waits for the dialog, as a
    // purchase does, goes on with the account
    [TestMethod]
    public Task A_phones_page_signs_in_and_ends_the_dialog()
    {
        return RunUi(async () => {
            var host = await StartSignIn(CreateMethods());
            var dialog = await OpenDialog(host);
            await SettleUntil(() => dialog.WebButton.IsVisible, "The page is not offered.");

            Click(dialog.WebButton);
            await SettleUntil(() => dialog.WebStep.IsVisible, "The dialog doesn't say where the sign-in goes on.");
            Assert.IsFalse(dialog.WebOptions.IsVisible);
            Assert.IsFalse(dialog.Result.IsCompleted);

            Provider.PageAnswer.SetResult();
            await SettleUntil(() => dialog.Result.IsCompleted, "The dialog stays after the sign-in.");
            Assert.IsNotNull(VhApp.Account);
            Assert.IsNull(Provider.SignInCalls.Single().PageUrl);
        });
    }

    // On a computer the window opens the page in the browser, and then waits for it
    [TestMethod]
    public Task A_computers_page_opens_in_the_browser_and_is_waited_for()
    {
        return RunUi(async () => {
            var host = await StartSignIn(CreateMethods(isPageOpenedByUi: true));
            var shell = new LinkRecordingShell();
            AvaloniaUiHosting.Shell = shell;
            try {
                var dialog = await OpenDialog(host);
                await SettleUntil(() => dialog.SignUpButton.IsVisible, "No account can be made.");

                Click(dialog.SignUpButton);
                await SettleUntil(() => Provider.SignInCalls.Count == 2, "The page is not waited for.");
                Assert.AreEqual(TestAuthenticationProvider.PageUrl, shell.OpenedLinks.Single());
                Assert.IsTrue(Provider.SignInCalls[0].IsSignUp);
                Assert.AreEqual(AuthProviders.OpenId, Provider.SignInCalls[1].ProviderId);
                Assert.AreEqual(TestAuthenticationProvider.PageUrl, Provider.SignInCalls[1].PageUrl);

                Provider.PageAnswer.SetResult();
                await SettleUntil(() => dialog.Result.IsCompleted, "The dialog stays after the sign-in.");
                Assert.IsNotNull(VhApp.Account);
            }
            finally {
                AvaloniaUiHosting.Shell = null;
            }
        });
    }

    // whoever closes the page is back where they pressed, with nothing said; what went wrong is said there
    [TestMethod]
    public Task A_page_that_signs_nobody_in_leads_back_to_the_choice()
    {
        return RunUi(async () => {
            var host = await StartSignIn(CreateMethods());
            var dialog = await OpenDialog(host);
            await SettleUntil(() => dialog.WebButton.IsVisible, "The page is not offered.");

            Click(dialog.WebButton);
            Provider.PageAnswer.SetException(new OperationCanceledException("The person closed the page."));
            await SettleUntil(() => dialog.PasswordStep.IsVisible, "The dialog does not go back.");
            Assert.IsTrue(dialog.WebOptions.IsVisible);
            Assert.IsFalse(dialog.WebError.IsVisible);

            Provider.PageAnswer = new TaskCompletionSource();
            Click(dialog.WebButton);
            Provider.PageAnswer.SetException(new InvalidOperationException("The page's answer is no good."));
            await SettleUntil(() => dialog.WebError.IsVisible, "The failure is not said.");
            Assert.AreEqual("The page's answer is no good.", dialog.WebError.Text);
            Assert.IsTrue(dialog.PasswordStep.IsVisible);
        });
    }

    // the dialog's own way out, and Back, end the wait for the page: nobody is signed in behind it
    [TestMethod]
    public Task A_dialog_that_closes_waits_for_the_page_no_more()
    {
        return RunUi(async () => {
            var host = await StartSignIn(CreateMethods());
            var dialog = await OpenDialog(host);
            await SettleUntil(() => dialog.WebButton.IsVisible, "The page is not offered.");
            Click(dialog.WebButton);
            await SettleUntil(() => dialog.WebStep.IsVisible, "The dialog doesn't say where the sign-in goes on.");

            Click(dialog.CancelButton);
            Settle();
            Provider.PageAnswer.SetResult();
            Settle();
            Assert.IsFalse(await dialog.Result);
            Assert.IsNull(Provider.UserId);
        });
    }

    // A TV has no browser for the page: an account is made on the phone, by the address in a QR code, and the password that
    // it was given is typed here
    [TestMethod]
    public Task A_TV_shows_where_an_account_is_made()
    {
        return RunUi(async () => {
            var methods = new SignInMethods {
                Methods = [new SignInMethod { ProviderId = AuthProviders.Password }],
                SignUpUrl = SignUpUrl
            };

            var host = await StartSignIn(methods, isTv: true);
            Assert.IsTrue(VhApp.IsTvUi);
            var dialog = await OpenDialog(host);
            await SettleUntil(() => dialog.SignUpButton.IsVisible, "No account can be made.");
            Assert.IsFalse(dialog.WebButton.IsVisible);
            Assert.IsFalse(dialog.FormProviders.IsVisible);

            Click(dialog.SignUpButton);
            await SettleUntil(() => host.DialogContent.Content is OpenOnPhoneDialog, "The address is not shown.");
            var addressDialog = Assert.IsInstanceOfType<OpenOnPhoneDialog>(host.DialogContent.Content);
            Assert.AreEqual(SignUpUrl.AbsoluteUri, addressDialog.AddressText.Text);
            Assert.IsEmpty(Provider.SignInCalls);
        });
    }

    // a backend without such a page, as WHMCS's, has the dialog as it was
    [TestMethod]
    public Task A_backend_without_a_page_offers_none()
    {
        return RunUi(async () => {
            var host = await StartSignIn(signInMethods: null);
            var dialog = await OpenDialog(host);
            Settle();
            Assert.IsTrue(dialog.PasswordStep.IsVisible);
            Assert.IsFalse(dialog.WebOptions.IsVisible);
        });
    }

    // the build's own ways, as the account website takes them, then its page's, and the page itself
    private static SignInMethods CreateMethods(bool hasGoogle = false, bool isPageOpenedByUi = false)
    {
        IReadOnlyList<string> ownIds = hasGoogle ? [AuthProviders.Google, AuthProviders.Password] : [AuthProviders.Password];
        IReadOnlyList<string> pageIds = [AuthProviders.Apple, AuthProviders.Google, "example", AuthProviders.OpenId];
        return new SignInMethods {
            Methods = ownIds.Select(x => new SignInMethod { ProviderId = x })
                .Concat(pageIds.Except(ownIds).Select(x => new SignInMethod { ProviderId = x, IsPageOpenedByUi = isPageOpenedByUi }))
                .ToArray(),
            SignUpUrl = SignUpUrl
        };
    }

    private Task<MainView> StartSignIn(SignInMethods? signInMethods, bool hasGoogle = false, bool isTv = false,
        string? cultureCode = null)
    {
        Provider.ProviderIds = hasGoogle ? [AuthProviders.Google, AuthProviders.Password] : [AuthProviders.Password];
        Provider.SignInMethods = signInMethods;
        var app = CreateApp(x => x.AccountProvider = _accountProvider);
        ImportProfile(app);
        if (isTv)
            app.UserSettings.DebugData1 = DebugCommands.TvMode;

        if (cultureCode != null)
            app.UserSettings.CultureCode = cultureCode;

        return StartUi();
    }

    private async Task<SignInDialog> OpenDialog(MainView host)
    {
        var dialog = new SignInDialog(host);
        _ = host.ShowDialog(dialog, TestCt);
        await SettleUntil(() => host.DialogContent.Content == dialog, "The dialog does not open.");
        return dialog;
    }

    private static void Click(Button button)
    {
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }
}
