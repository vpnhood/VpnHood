using Avalonia.Controls;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Common;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppUi.Avalonia.Classic.Resources;
using VpnHood.AppUi.Avalonia.Classic.ViewModels;
using VpnHood.AppLogic.Api.Settings;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

public partial class SplitCountriesView : UserControl, IPage, ILeaveGuard
{
    private readonly MainView _host;
    private IReadOnlyList<FilterItem> _items = [];
    private bool _isListLoaded;

    public SplitCountriesView(MainView host)
    {
        _host = host;
        InitializeComponent();
        var s = Strings.Current;
        IncludeAllRow.Title = s.IncludeAll;
        IncludeAllRow.Description = s.IncludeAllDesc;
        ExcludeMyCountryRow.Title = s.ExcludeMyCountry;
        ExcludeMyCountryRow.Description = s.SplitExcludeMyCountryDesc;
        ExcludeMyCountryRow.ChipLabel = s.Recommended;
        ExcludeListRow.Title = s.CustomIncludeList;
        ExcludeListRow.Description = s.CustomIncludeListDesc;
        Show();
    }

    private static SplitTunnelingSettings Split => VhApp.UserSettings.SplitTunneling;
    private static bool IsListMode => Split.CountryMode == SplitCountryMode.ExcludeList;

    private void Show()
    {
        var isEnabled = Split.Enabled;
        IncludeAllRow.IsChecked = Split.CountryMode == SplitCountryMode.IncludeAll;
        ExcludeMyCountryRow.IsChecked = Split.CountryMode == SplitCountryMode.ExcludeMyCountry;
        ExcludeListRow.IsChecked = IsListMode;
        IncludeAllRow.IsDisabled = !isEnabled;
        ExcludeMyCountryRow.IsDisabled = !isEnabled;
        ExcludeListRow.IsDisabled = !isEnabled;
        ModeCard.Opacity = isEnabled ? 1 : 0.5;
        List.IsVisible = IsListMode;
        List.IsDisabled = !isEnabled;
        if (IsListMode && !_isListLoaded)
            _ = LoadCountries(CancellationToken.None);
    }

    // The countries the split database knows, the excluded ones OFF. The smaller group comes first,
    // so the exceptions are in view whichever way the list leans.
    private async Task LoadCountries(CancellationToken cancellationToken)
    {
        _isListLoaded = true;
        List.IsLoading = true;
        try {
            var excluded = Split.Countries;
            var countryCodes = await VhApp.Api.App.GetSupportedSplitCountries(cancellationToken);
            // the flags together: at once from a folder, in one round from a web server
            var mapped = await Task.WhenAll(countryCodes.Select(async countryCode => new FilterItem {
                Id = countryCode,
                Name = CountryNames.Get(countryCode),
                Icon = AppAssets.FlagPath(countryCode) is { } flagPath
                    ? await AppAssets.LoadBitmapAsync(flagPath, cancellationToken)
                    : null,
                IsSelected = !excluded.Contains(countryCode, StringComparer.OrdinalIgnoreCase)
            }));

            var onCount = mapped.Count(x => x.IsSelected);
            var isOnMinority = onCount < mapped.Length - onCount;
            _items = mapped.OrderBy(x => x.IsSelected == isOnMinority ? 0 : 1)
                .ThenBy(x => x.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToArray();
            List.Items = _items;
        }
        catch (Exception ex) {
            _isListLoaded = false;
            await _host.ProcessError(ex, cancellationToken);
        }
        finally {
            List.IsLoading = false;
        }
    }

    private async Task Choose(SplitCountryMode mode, CancellationToken cancellationToken)
    {
        try {
            if (mode == SplitCountryMode.ExcludeMyCountry)
                Split.Countries = [];
            Split.CountryMode = mode;
            await VhApp.SaveUserSettings(VhApp.UserSettings, cancellationToken);
            Show();
            _host.ViewModel.Refresh();
        }
        catch (Exception ex) {
            await _host.ProcessError(ex, cancellationToken);
        }
    }

    private void OnIncludeAllClick(object? sender, EventArgs e) =>
        Choose(SplitCountryMode.IncludeAll, CancellationToken.None).Forget("Could not choose the countries' split.");

    private void OnExcludeMyCountryClick(object? sender, EventArgs e) =>
        Choose(SplitCountryMode.ExcludeMyCountry, CancellationToken.None).Forget("Could not choose the countries' split.");

    private void OnExcludeListClick(object? sender, EventArgs e) =>
        Choose(SplitCountryMode.ExcludeList, CancellationToken.None).Forget("Could not choose the countries' split.");

    // the setting follows the switches; the save waits for the leave
    private void OnSelectionChanged(object? sender, EventArgs e)
    {
        Split.Countries = _items.Where(x => !x.IsSelected).Select(x => x.Id).ToArray();
    }

    private void OnTurnedOn(object? sender, EventArgs e)
    {
        Show();
    }

    public async Task<bool> CanLeave(CancellationToken cancellationToken)
    {
        if (IsListMode && Split.Countries.Count >= AppText.AllCountriesCount) {
            await _host.ShowError(Strings.Current.AllCountriesExcludedErrorMsg, cancellationToken);
            return false;
        }

        try {
            await VhApp.SaveUserSettings(VhApp.UserSettings, cancellationToken);
            _host.ViewModel.Refresh();
            return true;
        }
        catch (Exception ex) {
            await _host.ProcessError(ex, cancellationToken);
            return false;
        }
    }

    public void FocusDefault()
    {
        if (!Split.Enabled) {
            Header.FocusBack();
            return;
        }

        var chosen = IncludeAllRow.IsChecked ? IncludeAllRow : ExcludeMyCountryRow.IsChecked ? ExcludeMyCountryRow : ExcludeListRow;
        chosen.LandFocus();
    }
}
