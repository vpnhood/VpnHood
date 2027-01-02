using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Microsoft.Extensions.Logging;
using VpnHood.AppUi.Common;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppUi.Avalonia.Classic.Controls;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppLogic.Api.Accounts;
using VpnHood.AppLogic.Api.App;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;

public partial class SignInDialog : DialogBase
{
    private readonly MainView _host;
    private string? _primaryProviderId = VhApp.PrimaryProviderId; // the store's; null once the account website doesn't take it
    private readonly CancellationTokenSource _providerSignInCts = new();
    private readonly bool _hasChoice; // whether it opens on what needs no typing, the form a step away
    private bool _isWorking;
    private bool _isPasswordResetAsked;
    private bool _isPrimaryOnPage; // where this UI opens the page, as in the browser of a TV's phone
    private bool _isSignUpOnPhone; // a TV's
    private Uri? _passwordResetUrl;
    private Uri? _signUpUrl;
    private IReadOnlyList<string> _pageProviderIds = [AuthProviders.OpenId]; // who are asked on the account website's page
    private Control _challengeOrigin; // the step that a second factor came of, and that a spent one goes back to

    // returnedUrl: the address by which the page of a sign-in led the browser back here, which this dialog goes on with
    public SignInDialog(MainView host, Uri? returnedUrl = null)
    {
        _host = host;
        InitializeComponent();
        _challengeOrigin = PasswordStep;
        var s = Strings.Current;

        StartProviders.IsVisible = _primaryProviderId != null;
        if (_primaryProviderId != null)
            StartProviders.Children.Add(CreateProviderButton(_primaryProviderId, OnPrimaryClick));

        // a TV types with a remote: its phone can do all of it instead
        PhoneButton.IsVisible = VhApp.IsTvUi;
        PhoneButton.Classes.Add(_primaryProviderId != null ? "btn-secondary" : "btn-main");

        // the email form a step away
        _hasChoice = _primaryProviderId != null || VhApp.IsTvUi;
        var hasPassword = VhApp.HasPasswordSignIn;
        OrRow.IsVisible = _hasChoice && hasPassword;
        EmailButton.IsVisible = hasPassword;
        EmailScopeHint.IsVisible = EmailButton.IsVisible;

        PasswordTitle.Text = _hasChoice ? s.SignInWithEmail : s.SignIn;
        EmailBox.PlaceholderText = s.Email;
        PasswordBox.PlaceholderText = s.Password;
        CodeBox.PlaceholderText = s.TwoFactorCode;

        // however the dialog goes, nobody waits for a provider's page after it
        Closed += (_, _) => _providerSignInCts.Cancel();
        _ = ShowMethodsWhenAvailable(CancellationToken.None);

        // with nothing to choose, the dialog opens on the form itself
        if (!_hasChoice)
            ShowStep(PasswordStep);

        if (returnedUrl != null)
            _ = SignInWithProvider(new SignInOptions { ProviderId = AuthProviders.OpenId, PageUrl = returnedUrl });
    }

    // for a sign-in with the store's provider that passed, and that the account's second factor completes
    public static SignInDialog CreateForSecondFactor(MainView host)
    {
        var dialog = new SignInDialog(host);
        dialog.ShowChallenge(dialog.StartStep);
        return dialog;
    }

    private static SignInProviderButton CreateProviderButton(string providerId, EventHandler<RoutedEventArgs> clickHandler)
    {
        var button = new SignInProviderButton(providerId);
        button.Click += clickHandler;
        return button;
    }

    // brand names are not translated; an unknown id is capitalized rather than left blank
    private string PrimaryProviderName()
    {
        var id = _primaryProviderId ?? "";
        return id.ToLowerInvariant() switch {
            "apple" => "Apple",
            "google" => "Google",
            "microsoft" => "Microsoft",
            "" => "",
            _ => char.ToUpperInvariant(id[0]) + id[1..]
        };
    }

    public override void FocusDefault()
    {
        if (StartStep.IsVisible) (StartProviders.Children.FirstOrDefault() ?? PhoneButton).LandFocus();
        else if (PasswordStep.IsVisible) {
            // A phone's keyboard would come up over the ways in beneath the form, for a person who hasn't said yet that they want
            // to type. A browser on another device is most often a phone's
            var isOnPhone = VhApp.IsRemote || VhApp.Descriptor.OsType is AppOsType.Android or AppOsType.Ios;
            (isOnPhone && !_hasChoice ? (Control)CancelButton : EmailBox).LandFocus();
        }
        else if (ChallengeStep.IsVisible) CodeBox.LandFocus();
        else if (WebStep.IsVisible) CancelButton.LandFocus();
        else SavedButton.LandFocus();
    }

    private void ShowStep(Control step)
    {
        StartStep.IsVisible = step == StartStep;
        PasswordStep.IsVisible = step == PasswordStep;
        WebStep.IsVisible = step == WebStep;
        ChallengeStep.IsVisible = step == ChallengeStep;
        BackupStep.IsVisible = step == BackupStep;
        CancelButton.IsVisible = step != BackupStep;
        PasswordError.IsVisible = false;
        CodeError.IsVisible = false;
        WebError.IsVisible = false;
        ShowWebOptions();
        if (step == PasswordStep)
            _ = ShowForgotWhenAvailable(CancellationToken.None);
        FocusDefault();
    }

    // How the account website lets a person in, asked for once, as the dialog opens on what the build has by itself: the
    // providers that only its page has, the page itself, and where a new person makes an account.
    private async Task ShowMethodsWhenAvailable(CancellationToken cancellationToken)
    {
        try {
            var signInMethods = await VhApp.Api.Account.GetSignInMethods(cancellationToken);
            var providerIds = signInMethods.Methods.Select(x => x.ProviderId).ToArray();
            _pageProviderIds = signInMethods.Methods.Where(x => x.HasPage).Select(x => x.ProviderId).ToArray();
            if (_primaryProviderId is { } primaryId && !providerIds.Contains(primaryId))
                DropPrimary();

            // the store's button stands alone above "or" till then, and the form with no store's button above all of them
            var providers = _primaryProviderId != null ? StartProviders : FormProviders;
            foreach (var providerId in providerIds.Where(x => SignInProviderButton.IsKnown(x) && x != _primaryProviderId))
                providers.Children.Add(CreateProviderButton(providerId, OnProviderClick));

            FormProviders.IsVisible = FormProviders.Children.OfType<SignInProviderButton>().Any();
            WebButton.IsVisible = providerIds.Contains(AuthProviders.OpenId);
            _isPrimaryOnPage = signInMethods.Methods.Any(x => x.ProviderId == _primaryProviderId && x.IsPageOpenedByUi);

            // the page that can't answer the app here is still where an account is made
            _signUpUrl = signInMethods.SignUpUrl;
            _isSignUpOnPhone = VhApp.IsTvUi && signInMethods.RemoteMethods.Any(x => x.ProviderId == AuthProviders.OpenId);
            SignUpButton.IsVisible = _signUpUrl != null && (WebButton.IsVisible || MainView.IsExternalLinkUsable);
            ShowWebOptions();
        }
        catch (Exception ex) {
            // the build's own ways stay
            VhLogger.Instance.LogWarning(ex, "Could not get the account website's sign-in methods.");
        }
    }

    // The account website takes the store's provider from another app, or from none: what is left is the form, a step nearer
    private void DropPrimary()
    {
        _primaryProviderId = null;
        StartProviders.Children.Clear();
        StartProviders.IsVisible = false;
        OrRow.IsVisible = OrRow.IsVisible && VhApp.IsTvUi;
        if (StartStep.IsVisible && EmailButton.IsVisible && !VhApp.IsTvUi)
            ShowStep(PasswordStep);
    }

    private void ShowWebOptions()
    {
        WebOptions.IsVisible = (WebButton.IsVisible || SignUpButton.IsVisible) && (StartStep.IsVisible || PasswordStep.IsVisible);
    }

    // The one place the account website appears: asked once, when the password form first shows,
    // and offered only when it names its page and a browser - or a TV's phone - can open it.
    private async Task ShowForgotWhenAvailable(CancellationToken cancellationToken)
    {
        if (_isPasswordResetAsked || !MainView.IsExternalLinkUsable)
            return;

        _isPasswordResetAsked = true;
        try {
            _passwordResetUrl = await VhApp.Api.Account.GetPasswordResetUrl(cancellationToken);
            ForgotButton.IsVisible = _passwordResetUrl != null;
        }
        catch (Exception ex) {
            // the form works without it: the link stays hidden
            VhLogger.Instance.LogWarning(ex, "Could not get the password-reset page.");
        }
    }

    private async void OnPrimaryClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (_isPrimaryOnPage && _primaryProviderId != null) {
                await SignInWithProvider(new SignInOptions { ProviderId = _primaryProviderId });
                return;
            }

            Close();
            try {
                await _host.ViewModel.SignIn(onPurchase: false, CancellationToken.None);
            }
            catch (Exception ex) {
                await _host.ProcessError(ex, CancellationToken.None);
            }
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnProviderClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (sender is SignInProviderButton button)
                await SignInWithProvider(new SignInOptions { ProviderId = button.ProviderId });
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnWebClick(object? sender, RoutedEventArgs e)
    {
        try {
            await SignInWithProvider(new SignInOptions { ProviderId = AuthProviders.OpenId });
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    // A new account is signed in at once where the page can answer the app, as in the browser of a TV's phone. Where it can't,
    // the account is made on the website, and its email and password are typed here
    private async void OnSignUpClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (WebButton.IsVisible)
                await SignInWithProvider(new SignInOptions { ProviderId = AuthProviders.OpenId, IsSignUp = true });
            else if (_isSignUpOnPhone)
                ShowPairing();
            else if (_signUpUrl is { } url)
                await _host.OpenLink(url, Strings.Current.CreateAccount, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private void OnPhoneClick(object? sender, RoutedEventArgs e)
    {
        ShowPairing();
    }

    // the phone does it all, for the TV: the pairing page takes this dialog's place
    private void ShowPairing()
    {
        Close();
        _host.Navigate(new PairingView(_host, Strings.Current.RemoteAccessHintSignIn));
    }

    private void OnEmailClick(object? sender, RoutedEventArgs e)
    {
        ShowStep(PasswordStep);
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    private void OnSavedClick(object? sender, RoutedEventArgs e)
    {
        Close(true);
    }

    private void OnFieldChanged(object? sender, TextChangedEventArgs e)
    {
        SubmitPasswordButton.IsEnabled = !_isWorking && !string.IsNullOrWhiteSpace(EmailBox.Text) && !string.IsNullOrEmpty(PasswordBox.Text);
        SubmitCodeButton.IsEnabled = !_isWorking && !string.IsNullOrWhiteSpace(CodeBox.Text);
    }

    private async void OnPasswordKeyDown(object? sender, KeyEventArgs e)
    {
        try {
            if (e.Key != Key.Enter || !SubmitPasswordButton.IsEnabled) return;
            e.Handled = true;
            await SubmitPassword(CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnCodeKeyDown(object? sender, KeyEventArgs e)
    {
        try {
            if (e.Key != Key.Enter || !SubmitCodeButton.IsEnabled) return;
            e.Handled = true;
            await SubmitChallenge(CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnSubmitPasswordClick(object? sender, RoutedEventArgs e)
    {
        try {
            await SubmitPassword(CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnSubmitCodeClick(object? sender, RoutedEventArgs e)
    {
        try {
            await SubmitChallenge(CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnForgotClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (_passwordResetUrl is { } url)
                await _host.OpenLink(url, Strings.Current.ForgotPassword, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    // The dialog stays until the page has answered: whoever closes the page is back at the choice
    private async Task SignInWithProvider(SignInOptions signInOptions)
    {
        Control step = StartStep.IsVisible ? StartStep : PasswordStep;

        // the device's own sign-in is over the app, and there is no browser to speak of
        var hasPage = _pageProviderIds.Contains(signInOptions.ProviderId);
        WebTitle.Text = VhApp.IsRemote || !hasPage ? Strings.Current.SignIn : Strings.Current.ContinueInBrowserTitle;
        WebDescription.IsVisible = !VhApp.IsRemote && hasPage;
        ShowStep(WebStep);
        try {
            var result = await _host.ViewModel.SignInWithProvider(signInOptions, _providerSignInCts.Token);
            if (result.State == SignInState.SignedIn)
                Close(true);
            else
                ShowChallenge(step);
        }
        catch (Exception ex) {
            // closed meanwhile, which ended the wait
            if (_providerSignInCts.IsCancellationRequested)
                return;

            ShowStep(step);
            if (ErrorMessages.For(ex, AppErrors.Context) is ErrorMessage.Ignored)
                return;

            WebError.Text = MessageFor(ex);
            WebError.IsVisible = true;
        }
    }

    private async Task SubmitPassword(CancellationToken cancellationToken)
    {
        _isWorking = true;
        SubmitPasswordButton.IsEnabled = false;
        WebOptions.IsEnabled = false;
        try {
            var result = await _host.ViewModel.SignInWithPassword(EmailBox.Text?.Trim() ?? "", PasswordBox.Text ?? "",
                cancellationToken);
            if (result.State != SignInState.SignedIn) {
                ShowChallenge(PasswordStep);
                return;
            }
            Close(true);
        }
        catch (Exception ex) {
            PasswordError.Text = MessageFor(ex);
            PasswordError.IsVisible = true;
        }
        finally {
            _isWorking = false;
            WebOptions.IsEnabled = true;
            OnFieldChanged(null, null!);
        }
    }

    // the password is right, or the provider's word; nothing is signed in until the second factor answers
    private void ShowChallenge(Control origin)
    {
        _challengeOrigin = origin;
        CodeBox.Text = "";
        ShowStep(ChallengeStep);
    }

    private async Task SubmitChallenge(CancellationToken cancellationToken)
    {
        _isWorking = true;
        SubmitCodeButton.IsEnabled = false;
        try {
            var result = await _host.ViewModel.CompleteSignInChallenge(CodeBox.Text?.Trim() ?? "", cancellationToken);
            if (result.NewBackupCode is { } backupCode) {
                // the backup code was spent and rotated - the only time the new one is shown
                BackupCodeText.Text = backupCode;
                ShowStep(BackupStep);
                return;
            }
            Close(true);
        }
        catch (Exception ex) {
            CodeError.Text = MessageFor(ex);
            CodeError.IsVisible = true;
            // a spent or expired challenge restarts from where it came, with the message saying why
            if (CodeOf(ex) == "invalid_challenge") {
                var message = CodeError.Text;
                var error = _challengeOrigin == PasswordStep ? PasswordError : WebError;
                ShowStep(_challengeOrigin);
                error.Text = message;
                error.IsVisible = true;
            }
        }
        finally {
            _isWorking = false;
            OnFieldChanged(null, null!);
        }
    }

    // the portal's machine code is the contract; its English detail the fallback for a code this
    // build does not know
    private static string? CodeOf(Exception ex)
    {
        return ex.ToApiError().Data.GetValueOrDefault("Code");
    }

    private string MessageFor(Exception ex)
    {
        var s = Strings.Current;
        return CodeOf(ex) switch {
            "invalid_credentials" => s.SignInInvalidCredentials,
            "too_many_attempts" => s.SignInCooldown,
            "invalid_code" => s.SignInWrongCode,
            "invalid_challenge" => s.SignInChallengeExpired,
            "unsupported_two_factor" => s.SignInUnsupportedTwoFactor,
            "password_change_required" => s.SignInPasswordChangeRequired,
            "account_deletion_pending" => s.SignInDeletionPending,
            "web_sign_in_required" => s.SignInWebRequired,
            "no_account" => _primaryProviderId != null ? s.SignInNoAccountWithProvider(PrimaryProviderName()) : s.SignInNoAccount,
            "account_ambiguous" => s.SignInAccountAmbiguous,
            _ => ex.Message
        };
    }
}
