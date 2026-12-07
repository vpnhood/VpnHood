using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using VpnHood.AppUi.Common;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;

public partial class CustomEndpointDialog : DialogBase
{
    private readonly MainView _host;
    private readonly Guid _vpnProfileId;

    public CustomEndpointDialog(MainView host, VpnProfileInfo profile)
    {
        _host = host;
        _vpnProfileId = profile.VpnProfileId;
        InitializeComponent();
        EndpointBox.PlaceholderText = Strings.Current.CustomEndpointPlaceHolder;
        EndpointBox.Text = profile.CustomServerEndpoints?.FirstOrDefault()?.ToString();
        EnabledSwitch.IsChecked = profile.IsCustomServerEndpointsEnabled;
    }

    public override void FocusDefault()
    {
        EndpointBox.LandFocus();
    }

    private void OnEnabledClick(object? sender, RoutedEventArgs e)
    {
        EnabledSwitch.IsChecked = EnabledSwitch.IsChecked != true;
    }

    private void OnEndpointChanged(object? sender, TextChangedEventArgs e)
    {
        ErrorText.IsVisible = false;
    }

    private async void OnEndpointKeyDown(object? sender, KeyEventArgs e)
    {
        try {
            if (e.Key != Key.Enter) return;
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

    private async void OnSaveClick(object? sender, RoutedEventArgs e)
    {
        try {
            await Save(CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    // the app judges the address; one it refuses is said so under the field, and the dialog stays
    private async Task Save(CancellationToken cancellationToken)
    {
        _ = _host;
        var value = EndpointBox.Text?.Trim();
        try {
            await VhApp.Api.VpnProfiles.Update(_vpnProfileId, new VpnProfileUpdateParams {
                CustomServerEndpoints = new Patch<string[]?>(string.IsNullOrEmpty(value) ? null : [value]),
                IsCustomServerEndpointsEnabled = new Patch<bool>(EnabledSwitch.IsChecked == true)
            }, cancellationToken);
            Close(true);
        }
        catch (Exception ex) {
            LiveText.Say(ErrorText, string.IsNullOrEmpty(ex.Message) ? Strings.Current.CustomEndpointValidationError : ex.Message);
        }
    }
}
