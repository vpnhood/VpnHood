using Avalonia.Input;
using Avalonia.Interactivity;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Common;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;

// The password of a box with no screen's page (AppDescriptor.IsRemoteAccessKept). A new one signs every browser out,
// this page's too, so a browser page loads itself again and lands on the sign-in, where its password manager offers to
// keep the new one.
public partial class RemoteAccessPasswordDialog : DialogBase
{
    private readonly bool _isSet;

    public RemoteAccessPasswordDialog(bool isSet)
    {
        InitializeComponent();
        _isSet = isSet;
        var s = Strings.Current;
        TitleText.Text = isSet ? s.ChangePassword : s.RemoteAccessSetPasswordTitle;
        WhyText.IsVisible = !isSet;
        CurrentBox.IsVisible = isSet;
        CancelButton.Content = isSet ? s.Cancel : s.Later;
    }

    public override void FocusDefault()
    {
        (_isSet ? CurrentBox : NewBox).LandFocus();
    }

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        try {
            await Save(CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    // Enter in the last box shown saves: the confirm box, or the new one while its eye has the confirm box gone
    private async void OnPasswordKeyDown(object? sender, KeyEventArgs e)
    {
        try {
            if (e.Key != Key.Enter || !SaveButton.IsEnabled || (sender == NewBox && ConfirmBox.IsVisible))
                return;

            e.Handled = true;
            await Save(CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    // Checked here first, as the app checks again; a wrong entry is said on the dialog, which stays
    private async Task Save(CancellationToken cancellationToken)
    {
        var s = Strings.Current;
        var newPassword = NewBox.Text ?? "";
        if (newPassword.Length < RemoteAccessPasswordRequest.MinPasswordLength) {
            LiveText.Say(ErrorText, s.PasswordTooShort);
            return;
        }

        if (ConfirmBox.IsVisible && newPassword != ConfirmBox.Text) {
            LiveText.Say(ErrorText, s.PasswordsDoNotMatch);
            return;
        }

        SaveButton.IsEnabled = false;
        try {
            await VhApp.Api.App.SetRemoteAccessPassword(new RemoteAccessPasswordRequest {
                NewPassword = newPassword,
                CurrentPassword = _isSet ? CurrentBox.Text : null
            }, cancellationToken);
        }
        catch (UnauthorizedAccessException) {
            LiveText.Say(ErrorText, s.WrongCurrentPassword);
            return;
        }
        finally {
            SaveButton.IsEnabled = true;
        }

        if (VhApp.IsRemote && AvaloniaUiHosting.ReloadPage is { } reloadPage) {
            reloadPage();
            return;
        }

        Close(true);
    }
}
