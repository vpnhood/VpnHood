using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Avalonia.VisualTree;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Api.WebHost;
using VpnHood.AppLogic.App.Utils;
using VpnHood.AppLogic.Test;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.AppUi.Avalonia.Classic.Controls;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;
using VpnHood.AppUi.Common;
using VpnHood.AppUi.Test.Providers;
using ApiSignInOptions = VpnHood.AppLogic.Api.Accounts.SignInOptions;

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

    // A TV leads with what needs no typing: its store's own sign-in, where it has one, and its phone, with the same page as every
    // other device has. The form is a step away
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public Task A_TV_leads_with_its_phone(bool hasGoogle)
    {
        return RunUi(async () => {
            var host = await StartSignIn(CreateTvMethods(hasGoogle), hasGoogle, isTv: true);
            var dialog = await OpenDialog(host);
            await SettleUntil(() => dialog.SignUpButton.IsVisible, "No account can be made.");
            Assert.IsTrue(dialog.StartStep.IsVisible);
            Assert.IsTrue(dialog.PhoneButton.IsVisible);
            Assert.AreEqual(!hasGoogle, dialog.PhoneButton.Classes.Contains("btn-main"));
            Assert.AreEqual(hasGoogle, dialog.PhoneButton.Classes.Contains("btn-secondary"));

            // the ring is on the first of them
            var first = hasGoogle ? dialog.StartProviders.Children.Single() : dialog.PhoneButton;
            Assert.IsTrue(first.IsKeyboardFocusWithin, "The remote's ring is elsewhere.");

            Click(dialog.EmailButton);
            Assert.IsTrue(dialog.PasswordStep.IsVisible);
            Assert.IsTrue(dialog.EmailBox.IsFocused);
        });
    }

    // with nothing but the remote's arrows
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public Task A_TVs_remote_reaches_every_way(bool hasGoogle)
    {
        return RunUi(async () => {
            var host = await StartSignIn(CreateTvMethods(hasGoogle), hasGoogle, isTv: true);
            var dialog = await OpenDialog(host);
            await SettleUntil(() => dialog.SignUpButton.IsVisible, "No account can be made.");
            var window = TopLevel.GetTopLevel(dialog) ?? throw new InvalidOperationException("The dialog is not shown.");
            Control[] ways = hasGoogle
                ? [dialog.StartProviders.Children.Single(), dialog.PhoneButton, dialog.EmailButton, dialog.SignUpButton, dialog.CancelButton]
                : [dialog.PhoneButton, dialog.EmailButton, dialog.SignUpButton, dialog.CancelButton];

            foreach (var (index, way) in ways.Index()) {
                Assert.IsTrue(way.IsKeyboardFocusWithin, $"The ring is not on {way.Name ?? "the store's button"}, the way {index}.");
                window.KeyPress(Key.Down, RawInputModifiers.None, PhysicalKey.ArrowDown, null);
                Settle();
            }
        });
    }

    // both lead to the one code on the TV, whose page on the phone has all the ways in, and where an account is made
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public Task A_TVs_phone_signs_in_and_makes_an_account(bool isSignUp)
    {
        return RunUi(async () => {
            var host = await StartSignIn(CreateTvMethods(), isTv: true);
            var dialog = await OpenDialog(host);
            await SettleUntil(() => dialog.SignUpButton.IsVisible, "No account can be made.");
            Click(isSignUp ? dialog.SignUpButton : dialog.PhoneButton);
            await SettleUntil(() => dialog.Result.IsCompleted, "The dialog stays.");
            var pairingView = Assert.IsInstanceOfType<PairingView>(host.CurrentPage);
            Assert.AreEqual(Strings.Current.RemoteAccessHintSignIn, pairingView.HintText.Text);

            // the TV says at once whose account the phone put on it
            _accountProvider.Account = new Account { UserId = Guid.Empty.ToString(), Email = "someone@example.com" };
            await VhApp.Api.Account.SignIn(new ApiSignInOptions { ProviderId = AuthProviders.Password }, TestCt);
            await SettleUntil(() => pairingView.HintText.Text == Strings.Current.SignedInAsX("someone@example.com"),
                "The TV does not say who is signed in.");
        });
    }

    // Its keyboard would cover the ways in beneath the form: it stays down until the person chose to type
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task A_phones_keyboard_waits_for_a_person_who_types(bool hasGoogle)
    {
        return RunUi(async () => {
            var host = await StartSignIn(CreatePhoneMethods(), hasGoogle, isRemote: true);
            var dialog = await OpenDialog(host);
            if (hasGoogle)
                Click(dialog.EmailButton);

            await SettleUntil(() => dialog.PasswordStep.IsKeyboardFocusWithin || dialog.CancelButton.IsFocused, "Nothing has the focus.");
            Assert.IsTrue(dialog.PasswordStep.IsVisible);
            Assert.AreEqual(hasGoogle, dialog.EmailBox.IsFocused);
        });
    }

    // On the phone that is paired with a TV the page takes the place of the TV's own page, also for the button of the TV's store,
    // whose sheet would open on the TV
    [TestMethod]
    [DataRow("openid")]
    [DataRow("apple")]
    [DataRow("google")]
    public Task A_phones_browser_leaves_for_the_page(string providerId)
    {
        return RunUi(async () => {
            var host = await StartSignIn(CreatePhoneMethods(), hasGoogle: true, isRemote: true);
            Uri? leftForUrl = null;
            AvaloniaUiHosting.LeavePage = url => leftForUrl = url;
            try {
                var dialog = await OpenDialog(host);
                await SettleUntil(() => dialog.WebButton.IsVisible, "The page is not offered.");
                Click(providerId == AuthProviders.OpenId
                    ? dialog.WebButton
                    : dialog.StartProviders.Children.OfType<SignInProviderButton>().Single(x => x.ProviderId == providerId));

                await SettleUntil(() => leftForUrl != null, "The browser stays.");
                Assert.AreEqual(TestAuthenticationProvider.PageUrl, leftForUrl);
                Assert.AreEqual(providerId, Provider.SignInCalls.Single().ProviderId);

                // till then nothing is said of a page in another window, and the way out stays, as for whoever comes Back
                Assert.IsTrue(dialog.WebStep.IsVisible);
                Assert.IsFalse(dialog.WebDescription.IsVisible);
                Assert.IsFalse(dialog.Result.IsCompleted);
                Click(dialog.CancelButton);
                await SettleUntil(() => dialog.Result.IsCompleted, "The dialog stays.");
            }
            finally {
                AvaloniaUiHosting.LeavePage = null;
            }
        });
    }

    // The page leads the browser back to a new page of the UI, which opens the dialog where the one before had left, once: with who
    // is signed in, or the choice again and what went wrong
    [TestMethod]
    [DataRow("signed in")]
    [DataRow("said no")]
    [DataRow("failed")]
    public Task A_phones_browser_that_is_back_goes_on_in_the_dialog(string what)
    {
        return RunUi(async () => {
            var returnedUrl = new Uri("http://192.168.1.23:51234/sign-in-return?state=a-state");
            AvaloniaUiHosting.ReturnedUrl = returnedUrl;
            var host = await StartSignIn(CreatePhoneMethods(), isRemote: true);
            await SettleUntil(() => host.DialogContent.Content is SignInDialog, "The dialog does not open.");
            Assert.IsNull(AvaloniaUiHosting.ReturnedUrl);
            var dialog = Assert.IsInstanceOfType<SignInDialog>(host.DialogContent.Content);
            Assert.IsTrue(dialog.WebStep.IsVisible);
            await SettleUntil(() => Provider.SignInCalls.Count > 0, "The sign-in does not go on.");
            Assert.AreEqual((AuthProviders.OpenId, returnedUrl), (Provider.SignInCalls.Single().ProviderId, Provider.SignInCalls.Single().PageUrl));

            if (what == "signed in") {
                Provider.PageAnswer.SetResult();
                await SettleUntil(() => dialog.Result.IsCompleted, "The dialog stays after the sign-in.");
                Assert.IsNotNull(VhApp.Account);
                return;
            }

            Provider.PageAnswer.SetException(what == "failed"
                ? new InvalidOperationException("The page's answer is no good.")
                : new OperationCanceledException("The person said no."));

            await SettleUntil(() => dialog.PasswordStep.IsVisible, "The dialog does not go back.");
            Assert.AreEqual(what == "failed" ? "The page's answer is no good." : null, dialog.WebError.IsVisible ? dialog.WebError.Text : null);
            await SettleUntil(() => dialog.WebButton.IsVisible, "The page is not offered again.");
        });
    }

    // Where the page has no way back to a TV, an account is made on the website, by the address in a QR code, and the password that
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

    // Google's or Apple's own sheet is over the app: nobody is told of a browser. The account's second factor is asked for after it,
    // as after a password, and one that took too long leads back to where the person was
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task A_second_factor_comes_after_a_sheet(bool isTooLate)
    {
        return RunUi(async () => {
            var methods = CreateMethods() with {
                Methods = [
                    new SignInMethod { ProviderId = AuthProviders.Google }, new SignInMethod { ProviderId = AuthProviders.Password },
                    new SignInMethod { ProviderId = AuthProviders.OpenId, HasPage = true }
                ]
            };

            var host = await StartSignIn(methods);
            Provider.HasSecondFactor = true;
            Provider.ProviderIds = [AuthProviders.Password, AuthProviders.Google];
            var dialog = await OpenDialog(host);
            await SettleUntil(() => dialog.FormProviders.IsVisible, "Google is not offered.");
            var isBrowserNamed = false;
            dialog.WebStep.PropertyChanged += (_, _) => isBrowserNamed |= dialog.WebStep.IsVisible && dialog.WebDescription.IsVisible;
            Click(dialog.GetVisualDescendants().OfType<SignInProviderButton>().Single());
            await SettleUntil(() => dialog.ChallengeStep.IsVisible, "The second factor is not asked for.");
            Assert.IsFalse(isBrowserNamed, "The person is sent to a browser.");
            Assert.IsNull(VhApp.Account);

            if (isTooLate)
                Provider.SignInException = new InvalidOperationException("Too late.") { Data = { ["Code"] = "invalid_challenge" } };

            dialog.CodeBox.Text = "123456";
            Settle();
            Click(dialog.SubmitCodeButton);
            if (isTooLate) {
                await SettleUntil(() => dialog.PasswordStep.IsVisible, "The dialog does not go back.");
                Assert.IsTrue(dialog.PasswordError.IsVisible || dialog.WebError.IsVisible, "Nobody says why.");
                return;
            }

            await SettleUntil(() => dialog.Result.IsCompleted, "The dialog stays after the sign-in.");
            Assert.IsNotNull(VhApp.Account);
            Assert.AreEqual("123456", Provider.SignInCalls[1].TwoFactorCode);
        });
    }

    // the store's own button, which ends the dialog: the second factor has one of its own
    [TestMethod]
    public Task A_second_factor_comes_after_the_stores_button()
    {
        return RunUi(async () => {
            var host = await StartSignIn(CreateMethods(hasGoogle: true), hasGoogle: true);
            Provider.HasSecondFactor = true;
            var dialog = await OpenDialog(host);
            Click(dialog.StartProviders.Children.OfType<SignInProviderButton>().First());
            await SettleUntil(() => host.DialogContent.Content is SignInDialog { ChallengeStep.IsVisible: true }, "The second factor is not asked for.");
            var codeDialog = Assert.IsInstanceOfType<SignInDialog>(host.DialogContent.Content);
            codeDialog.CodeBox.Text = "123456";
            Settle();
            Click(codeDialog.SubmitCodeButton);
            await SettleUntil(() => codeDialog.Result.IsCompleted, "The dialog stays after the sign-in.");
            Assert.IsNotNull(VhApp.Account);
        });
    }

    // the shop takes Google from another app of its, or from none: what is left is the form, with what else the page has
    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public Task A_stores_button_that_the_backend_does_not_take_goes(bool isTv)
    {
        return RunUi(async () => {
            var methods = CreateMethods() with {
                Methods = new[] { AuthProviders.Password, AuthProviders.Apple, AuthProviders.OpenId }
                    .Select(x => new SignInMethod { ProviderId = x, HasPage = x != AuthProviders.Password })
                    .ToArray()
            };

            var host = await StartSignIn(methods, hasGoogle: true, isTv: isTv);
            var dialog = await OpenDialog(host);
            await SettleUntil(() => dialog.StartProviders.Children.Count == 0, "The store's button stays.");
            Assert.AreEqual(isTv, dialog.StartStep.IsVisible);
            Assert.AreEqual(!isTv, dialog.PasswordStep.IsVisible);
            await SettleUntil(() => dialog.FormProviders.IsVisible, "Apple is offered nowhere.");
            Assert.AreEqual(AuthProviders.Apple,
                dialog.GetVisualDescendants().OfType<SignInProviderButton>().Single(x => x.IsEffectivelyVisible).ProviderId);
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

    // a TV's own, and its phone's
    private static SignInMethods CreateTvMethods(bool hasGoogle = false)
    {
        return CreateMethods(hasGoogle, isPageOpenedByUi: true) with {
            Methods = (hasGoogle ? [AuthProviders.Google, AuthProviders.Password] : new[] { AuthProviders.Password })
                .Select(x => new SignInMethod { ProviderId = x })
                .ToArray(),
            RemoteMethods = CreatePhoneMethods().Methods
        };
    }

    // what a TV's web host tells the phone: the page has all the providers, whatever the TV has by itself
    private static SignInMethods CreatePhoneMethods()
    {
        return CreateMethods(isPageOpenedByUi: true);
    }

    // the build's own ways, as the account website takes them, then its page's, and the page itself
    private static SignInMethods CreateMethods(bool hasGoogle = false, bool isPageOpenedByUi = false)
    {
        IReadOnlyList<string> ownIds = hasGoogle ? [AuthProviders.Google, AuthProviders.Password] : [AuthProviders.Password];
        IReadOnlyList<string> pageIds = [AuthProviders.Apple, AuthProviders.Google, "example", AuthProviders.OpenId];
        return new SignInMethods {
            Methods = ownIds.Select(x => new SignInMethod { ProviderId = x })
                .Concat(pageIds.Except(ownIds).Select(x => new SignInMethod { ProviderId = x, HasPage = true, IsPageOpenedByUi = isPageOpenedByUi }))
                .ToArray(),
            SignUpUrl = SignUpUrl
        };
    }

    private Task<MainView> StartSignIn(SignInMethods? signInMethods, bool hasGoogle = false, bool isTv = false,
        bool isRemote = false, string? cultureCode = null)
    {
        Provider.ProviderIds = hasGoogle ? [AuthProviders.Google, AuthProviders.Password] : [AuthProviders.Password];
        Provider.SignInMethods = signInMethods;
        var app = CreateApp(x => {
            x.AccountProvider = _accountProvider;
            x.WebHostFactory = new VpnHoodAppWebHostFactory();
            x.WebRootZipAsset = TestAppHelper.CreateWebRootZip("sign-in-dialog-test");
        });

        ImportProfile(app);
        if (isTv)
            app.UserSettings.DebugData1 = DebugCommands.TvMode;

        if (cultureCode != null)
            app.UserSettings.CultureCode = cultureCode;

        return StartUi(isRemote ? RemoteAppApi.CreateApi(app.Api) : null);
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
