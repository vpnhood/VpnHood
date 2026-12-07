using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using VpnHood.AppUi.Common;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.AppLogic.Api.Sessions;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;

public partial class PremiumCodeDialog : DialogBase
{
    private readonly MainView _host;

    public PremiumCodeDialog(MainView host)
    {
        _host = host;
        InitializeComponent();
    }

    public override void FocusDefault()
    {
        CodeBox.LandFocus();
    }

    private void OnCodeChanged(object? sender, TextChangedEventArgs e)
    {
        ErrorText.IsVisible = false;
        ActivateButton.IsEnabled = !string.IsNullOrWhiteSpace(CodeBox.Text);
    }

    private async void OnCodeKeyDown(object? sender, KeyEventArgs e)
    {
        try {
            if (e.Key != Key.Enter || !ActivateButton.IsEnabled)
                return;
            e.Handled = true;
            await Activate(CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnActivateClick(object? sender, RoutedEventArgs e)
    {
        try {
            await Activate(CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private void OnCancelClick(object? sender, RoutedEventArgs e)
    {
        Close();
    }

    // The profile write is the ONE door (keyring plan §7): it makes the code work here at once, and
    // when somebody is signed in the app hands it to the account by itself. Against a live
    // subscription the code is saved and queued, not used, and this says so.
    private async Task Activate(CancellationToken cancellationToken)
    {
        var code = CodeBox.Text?.Trim() ?? "";
        var profileId = VhApp.State.VpnProfile?.VpnProfileId;
        if (profileId == null) {
            await _host.ShowError(Strings.Current.ProfileIdNotFoundDuringValidationMsg, cancellationToken);
            return;
        }

        try {
            await VhApp.Api.VpnProfiles.Update(profileId.Value, new VpnProfileUpdateParams {
                AccessCode = new Patch<string?>(code)
            }, cancellationToken);
        }
        catch (Exception) {
            LiveText.Say(ErrorText, Strings.Current.InvalidPremiumCodeNumbersMsg);
            return;
        }

        if (VhApp.IsPremiumByAccount) {
            Close(true);
            await VhApp.LoadAccount(true, cancellationToken);
            await _host.ViewModel.ReloadInfo(cancellationToken);
            _host.ShowSnackbar(Strings.Current.PremiumCodeSavedForLaterMsg);
            return;
        }

        // connect with the new code; a premium session confirms it
        Close(true);
        var pending = new PendingDialog();
        _ = _host.ShowDialog(pending, cancellationToken);
        try {
            await _host.ViewModel.ConnectWith(
                new ConnectRequest(profileId.Value, null, IsPremium: true, ConnectPlanId.Normal, GoToHome: false),
                cancellationToken);
            pending.Close();
            if (VhApp.IsConnected() && VhApp.IsPremiumUser)
                await _host.ShowDialog(new PremiumCodeCompleteDialog(_host), cancellationToken);
        }
        finally {
            pending.Close();
        }
    }
}
