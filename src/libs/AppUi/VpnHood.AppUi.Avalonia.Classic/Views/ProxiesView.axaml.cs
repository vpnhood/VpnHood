using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppUi.Common;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppUi.Avalonia.Classic.Controls;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;
using VpnHood.AppLogic.Api.Proxies;
using VpnHood.AppLogic.Api.Settings;
using Avalonia.Layout;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

public partial class ProxiesView : UserControl, IPage, IDisposable
{
    private const int ItemsPerPage = 10;
    private const string AutoRefreshKey = "enableAutoRefreshProxyList";
    private static readonly TimeSpan AutoRefreshPeriod = TimeSpan.FromSeconds(3);

    private readonly MainView _host;
    private readonly DispatcherTimer _refreshTimer;
    private IReadOnlyList<AppProxyEndPointInfo> _proxies = [];
    private int _totalCount;
    private int _page = 1;
    private string? _filter;
    private string? _oldUrl;
    private bool _isLoading;
    private bool _isReloadingUrl;
    private bool _isBusy;
    private bool _disposed;

    private static AppProxySettings ProxySettings => VhApp.UserSettings.ProxySettings;

    public ProxiesView(MainView host)
    {
        _host = host;
        InitializeComponent();
        var s = Strings.Current;
        _refreshTimer = new DispatcherTimer(AutoRefreshPeriod, DispatcherPriority.Background,
            (_, _) => _ = LoadProxies(showLoading: false, CancellationToken.None));

        // the mode
        foreach (var (mode, title) in new[] { (AppProxyMode.NoProxy, s.NoProxy), (AppProxyMode.Manual, s.Manual) })
            ModeMenu.Children.Add(MenuItem(title, cancellationToken => ChooseMode(mode, cancellationToken)));

        // AddByUrl's schedule
        foreach (var (interval, title) in IntervalOptions())
            IntervalMenu.Children.Add(MenuItem(title, cancellationToken => ChooseInterval(interval, cancellationToken)));

        // the list's menu
        ListMenu.Children.Add(MenuItem(s.AutoRefresh, Mdi.RefreshAuto, ToggleAutoRefresh));
        ListMenu.Children.Add(MenuItem(s.ProxyResetStates, Mdi.Refresh, cancellationToken => RunListAction(VhApp.Api.ProxyEndPoints.ResetStates, null, null, cancellationToken)));
        ListMenu.Children.Add(MenuItem(s.DisableAllFailed, Mdi.Cancel, cancellationToken => RunListAction(VhApp.Api.ProxyEndPoints.DisableAllFailed, s.DisableAllFailed, s.DisableAllFailedProxiesMsg, cancellationToken)));
        ListMenu.Children.Add(MenuItem(s.RemoveAllFailed, Mdi.DeleteAlert,
            cancellationToken => RunListAction(token => VhApp.Api.ProxyEndPoints.DeleteAll(deleteSucceeded: false, deleteFailed: true, deleteUnknown: false, deleteDisabled: false, token), s.RemoveAllFailed, s.RemoveAllFailedMsg, cancellationToken)));
        ListMenu.Children.Add(MenuItem(s.RemoveAllDisabled, Mdi.DeleteForever,
            cancellationToken => RunListAction(token => VhApp.Api.ProxyEndPoints.DeleteAll(deleteSucceeded: false, deleteFailed: false, deleteUnknown: false, deleteDisabled: true, token), s.RemoveAllDisabled, s.RemoveAllDisabledMsg, cancellationToken)));
        ListMenu.Children.Add(MenuItem(s.RemoveAll, Mdi.Delete,
            cancellationToken => RunListAction(token => VhApp.Api.ProxyEndPoints.DeleteAll(deleteSucceeded: true, deleteFailed: true, deleteUnknown: true, deleteDisabled: true, token), s.RemoveAll, s.RemoveAllProxiesMsg, cancellationToken), isError: true));

        // the filter
        FilterMenu.Children.Add(MenuItem(s.All, cancellationToken => ChooseFilter(null, cancellationToken)));
        FilterMenu.Children.Add(MenuItem(s.Succeeded, cancellationToken => ChooseFilter("succeeded", cancellationToken)));
        FilterMenu.Children.Add(MenuItem(s.Failed, cancellationToken => ChooseFilter("failed", cancellationToken)));
        FilterMenu.Children.Add(MenuItem(s.Disabled, cancellationToken => ChooseFilter("disabled", cancellationToken)));

        UrlBox.PlaceholderText = s.ProxyAutoUpdateUrlPlaceholder;
        ShowMode();
    }

    private static IReadOnlyList<(TimeSpan? Interval, string Title)> IntervalOptions()
    {
        var s = Strings.Current;
        return [
            (null, s.Never),
            (TimeSpan.FromMinutes(1), $"1 {s.Minute}"), (TimeSpan.FromMinutes(2), $"2 {s.Minutes}"), (TimeSpan.FromMinutes(3), $"3 {s.Minutes}"),
            (TimeSpan.FromMinutes(5), $"5 {s.Minutes}"), (TimeSpan.FromMinutes(10), $"10 {s.Minutes}"), (TimeSpan.FromMinutes(30), $"30 {s.Minutes}"),
            (TimeSpan.FromHours(1), $"1 {s.Hour}"), (TimeSpan.FromHours(2), $"2 {s.Hours}"), (TimeSpan.FromHours(4), $"4 {s.Hours}"),
            (TimeSpan.FromHours(5), $"5 {s.Hours}"), (TimeSpan.FromHours(12), $"12 {s.Hours}"), (TimeSpan.FromHours(24), $"24 {s.Hours}")
        ];
    }

    private Button MenuItem(string title, Func<CancellationToken, Task> action)
    {
        var item = new Button { Content = title };
        item.Classes.Add("menu-item");
        item.Click += (_, _) => {
            CloseFlyouts();
            action(CancellationToken.None).Forget($"Could not run the proxies' menu item {title}.");
        };
        return item;
    }

    private Button MenuItem(string title, string glyph, Func<CancellationToken, Task> action, bool isError = false)
    {
        var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        var icon = new TextBlock { Text = glyph, FontSize = 18, VerticalAlignment = VerticalAlignment.Center };
        icon.Classes.Add("mdi");
        if (isError) icon.Classes.Add("error");
        var text = new TextBlock { Text = title, VerticalAlignment = VerticalAlignment.Center };
        if (isError) text.Classes.Add("error");
        row.Children.Add(icon);
        row.Children.Add(text);
        var item = new Button { Content = row };
        item.Classes.Add("menu-item");
        item.Click += (_, _) => {
            CloseFlyouts();
            action(CancellationToken.None).Forget($"Could not run the proxies' menu item {title}.");
        };
        return item;
    }

    private void OnMenuButtonClick(object? sender, RoutedEventArgs e)
    {
        (sender as Button)?.FocusFirstMenuItem();
    }

    private void CloseFlyouts()
    {
        ModeButton.Flyout?.Hide();
        IntervalButton.Flyout?.Hide();
        MenuButton.Flyout?.Hide();
        FilterButton.Flyout?.Hide();
    }

    public void FocusDefault()
    {
        ModeButton.LandFocus();
    }

    // ---- the mode ----

    private void ShowMode()
    {
        var s = Strings.Current;
        var mode = ProxySettings.Mode;
        ModeText.Text = mode == AppProxyMode.Manual ? s.Manual : s.NoProxy;
        ProxyImage.MaxHeight = mode == AppProxyMode.Manual ? 130 : 280;
        ManualPanel.IsVisible = mode == AppProxyMode.Manual;
        if (mode == AppProxyMode.Manual) {
            LoadAutoUpdateSettings();
            _ = LoadProxies(showLoading: true, CancellationToken.None);
            StartPeriodicRefresh();
        }
        else {
            StopPeriodicRefresh();
        }
    }

    private async Task ChooseMode(AppProxyMode mode, CancellationToken cancellationToken)
    {
        try {
            var settings = VhApp.UserSettings;
            var previous = settings.ProxySettings.Mode;
            if (previous == mode)
                return;
            settings.ProxySettings.Mode = mode;
            try {
                await VhApp.SaveUserSettings(settings, cancellationToken);
            }
            catch (Exception ex) {
                settings.ProxySettings.Mode = previous;
                await _host.ProcessError(ex, cancellationToken);
                return;
            }
            ShowMode();
            _host.ViewModel.Refresh();
        }
        catch (Exception ex) {
            await this.ReportError(ex, cancellationToken);
        }
    }

    // ---- AddByUrl ----

    private void LoadAutoUpdateSettings()
    {
        var options = ProxySettings.AutoUpdateOptions;
        UrlBox.Text = options.Url?.AbsoluteUri;
        _oldUrl = UrlBox.Text;
        UrlSwitch.IsChecked = options.Url != null;
        UrlPanel.IsVisible = options.Url != null;
        ShowInterval();
        ShowUrlState();
    }

    private void ShowInterval()
    {
        var interval = ProxySettings.AutoUpdateOptions.Interval;
        IntervalText.Text = IntervalOptions().FirstOrDefault(x => x.Interval == interval).Title ?? Strings.Current.Never;
    }

    private bool HasUrl => !string.IsNullOrWhiteSpace(UrlBox.Text);

    private void ShowUrlState()
    {
        ReloadButton.IsEnabled = HasUrl && !_isReloadingUrl;
        IntervalButton.IsEnabled = HasUrl;
        AutoUpdateLabel.Opacity = HasUrl ? 1 : 0.5;
    }

    // turning the switch off forgets the address and its schedule
    private async void OnUrlSwitchClick(object? sender, RoutedEventArgs e)
    {
        try {
            var isOn = UrlSwitch.IsChecked != true;
            UrlSwitch.IsChecked = isOn;
            UrlPanel.IsVisible = isOn;
            if (isOn)
                return;
            UrlBox.Text = null;
            ProxySettings.AutoUpdateOptions.Interval = null;
            await SaveAutoUpdateSettings(CancellationToken.None);
            ShowInterval();
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private void OnUrlChanged(object? sender, TextChangedEventArgs e)
    {
        ShowUrlState();
    }

    private async void OnUrlLostFocus(object? sender, RoutedEventArgs e)
    {
        try {
            if (!HasUrl || UrlBox.Text == _oldUrl || _isReloadingUrl)
                return;
            await ReloadFromUrl(CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnReloadClick(object? sender, RoutedEventArgs e)
    {
        try {
            await ReloadFromUrl(CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async Task SaveAutoUpdateSettings(CancellationToken cancellationToken)
    {
        var settings = VhApp.UserSettings;
        var text = UrlBox.Text?.Trim();
        settings.ProxySettings.AutoUpdateOptions.Url = string.IsNullOrEmpty(text) ? null : new Uri(text);
        await VhApp.SaveUserSettings(settings, cancellationToken);
    }

    private async Task ReloadFromUrl(CancellationToken cancellationToken)
    {
        _isReloadingUrl = true;
        ReloadIcon.Classes.Set("spinner", true);
        ShowUrlState();
        try {
            await SaveAutoUpdateSettings(cancellationToken);
            await VhApp.Api.ProxyEndPoints.ReloadUrl(cancellationToken);
            _oldUrl = UrlBox.Text;
            _page = 1;
            await LoadProxies(showLoading: true, cancellationToken);
        }
        catch (Exception ex) {
            await _host.ProcessError(ex, cancellationToken);
        }
        finally {
            _isReloadingUrl = false;
            ReloadIcon.Classes.Set("spinner", false);
            ShowUrlState();
        }
    }

    private async Task ChooseInterval(TimeSpan? interval, CancellationToken cancellationToken)
    {
        try {
            ProxySettings.AutoUpdateOptions.Interval = interval;
            await SaveAutoUpdateSettings(cancellationToken);
            ShowInterval();
        }
        catch (Exception ex) {
            await this.ReportError(ex, cancellationToken);
        }
    }

    // ---- SavedProxies ----

    private async Task LoadProxies(bool showLoading, CancellationToken cancellationToken)
    {
        if (_disposed)
            return;
        var filter = _filter;
        try {
            _isLoading = true;
            if (showLoading) {
                LoadingPanel.IsVisible = true;
                ProxyList.IsVisible = false;
            }
            UpdateButtons();
            var result = await VhApp.Api.ProxyEndPoints.List(
                search: null,
                includeSucceeded: filter is null or "succeeded",
                includeFailed: filter is null or "failed",
                includeUnknown: filter is null,
                includeDisabled: filter is null or "disabled",
                recordIndex: (_page - 1) * ItemsPerPage,
                recordCount: ItemsPerPage,
                cancellationToken: cancellationToken);
            _proxies = result.Items;
            _totalCount = result.TotalCount;
            ShowProxies();
        }
        catch (Exception ex) {
            await _host.ProcessError(ex, cancellationToken);
        }
        finally {
            _isLoading = false;
            LoadingPanel.IsVisible = false;
            ProxyList.IsVisible = true;
            UpdateButtons();
        }
    }

    private void ShowProxies()
    {
        var s = Strings.Current;
        ProxyList.Children.Clear();
        for (var i = 0; i < _proxies.Count; i++) {
            var item = new ProxyListItem(_proxies[i], isLast: i == _proxies.Count - 1);
            item.Clicked += OnProxyClick;
            ProxyList.Children.Add(item);
        }
        EmptyText.IsVisible = _proxies.Count == 0;
        EmptyText.Text = _filter != null ? s.ProxyFilterNoResult : s.ProxyListEmpty;
        MenuButton.IsVisible = _proxies.Count > 0;
        FilterButton.IsVisible = _filter != null || _totalCount > ItemsPerPage;
        FilterText.Text = _filter switch { "succeeded" => s.Succeeded, "failed" => s.Failed, "disabled" => s.Disabled, _ => "Filter Status" };

        var totalPages = Math.Max(1, (_totalCount + ItemsPerPage - 1) / ItemsPerPage);
        Pagination.IsVisible = _totalCount > ItemsPerPage;
        PageText.Text = $"{_page} / {totalPages}";
        FirstPageButton.IsEnabled = _page > 1;
        PrevPageButton.IsEnabled = _page > 1;
        NextPageButton.IsEnabled = _page < totalPages;
        LastPageButton.IsEnabled = _page < totalPages;
        var start = _totalCount == 0 ? 0 : (_page - 1) * ItemsPerPage + 1;
        var end = Math.Min(_page * ItemsPerPage, _totalCount);
        PaginationText.Text = s.PaginationStatus(start, end, _totalCount);

        // ConnectionStatistics: worth a card once there is a list to speak of
        var stats = VhApp.State.ProxyConnectorStatus;
        StatsCard.IsVisible = _proxies.Count > 5 && stats != null;
        if (stats != null) {
            RecentSucceeded.Text = stats.SessionStatus.SucceededCount.ToString();
            RecentFailed.Text = stats.SessionStatus.FailedCount.ToString();
            ServersLabel.Text = $"{s.Servers} ({_totalCount})";
            ServersSucceeded.Text = stats.SucceededServerCount.ToString();
            ServersFailed.Text = stats.FailedServerCount.ToString();
            ServersDisabled.Text = stats.DisabledServerCount.ToString();
        }
    }

    private void UpdateButtons()
    {
        var isDisabled = _isBusy || _isLoading;
        MenuButton.IsEnabled = !isDisabled;
        AddButton.IsEnabled = !isDisabled;
        AddListButton.IsEnabled = !isDisabled;
        FilterButton.IsEnabled = !isDisabled;
    }

    private async Task RefreshList(CancellationToken cancellationToken)
    {
        _page = 1;
        await LoadProxies(showLoading: true, cancellationToken);
    }

    // a menu action, with its question first when it destroys something
    private async Task RunListAction(Func<CancellationToken, Task> action, string? confirmTitle, string? confirmMessage,
        CancellationToken cancellationToken)
    {
        try {
            if (confirmTitle != null && confirmMessage != null && !await _host.Confirm(confirmTitle, confirmMessage, cancellationToken))
                return;
            _isBusy = true;
            UpdateButtons();
            await action(cancellationToken);
            await RefreshList(cancellationToken);
        }
        catch (Exception ex) {
            await _host.ProcessError(ex, cancellationToken);
        }
        finally {
            _isBusy = false;
            UpdateButtons();
        }
    }

    private async Task ToggleAutoRefresh(CancellationToken cancellationToken)
    {
        try {
            var isOn = !UserCustomData.GetBool(AutoRefreshKey);
            await UserCustomData.SetBool(AutoRefreshKey, isOn, cancellationToken);
            if (isOn) StartPeriodicRefresh();
            else StopPeriodicRefresh();
        }
        catch (Exception ex) {
            await this.ReportError(ex, cancellationToken);
        }
    }

    // every few seconds while there is a session to learn from, without the loading skeleton
    private void StartPeriodicRefresh()
    {
        if (_refreshTimer.IsEnabled || VhApp.State.ConnectionState == AppConnectionState.None || !UserCustomData.GetBool(AutoRefreshKey))
            return;
        _refreshTimer.Start();
    }

    private void StopPeriodicRefresh()
    {
        _refreshTimer.Stop();
    }

    private async Task ChooseFilter(string? filter, CancellationToken cancellationToken)
    {
        try {
            _filter = filter;
            await RefreshList(cancellationToken);
        }
        catch (Exception ex) {
            await this.ReportError(ex, cancellationToken);
        }
    }

    private async void OnAddClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (await _host.ShowDialog(new ProxyEditDialog(_host, ProxySheetKind.Add, null), CancellationToken.None))
                await RefreshList(CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnAddListClick(object? sender, RoutedEventArgs e)
    {
        try {
            if (await _host.ShowDialog(new ProxyEditDialog(_host, ProxySheetKind.AddList, null), CancellationToken.None))
                await RefreshList(CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnProxyClick(object? sender, EventArgs e)
    {
        try {
            if (sender is not ProxyListItem item)
                return;
            if (await _host.ShowDialog(new ProxyEditDialog(_host, ProxySheetKind.Edit, item.Proxy), CancellationToken.None))
                await RefreshList(CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnFirstPageClick(object? sender, RoutedEventArgs e)
    {
        try {
            await GoToPage(1, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }
    private async void OnPrevPageClick(object? sender, RoutedEventArgs e)
    {
        try {
            await GoToPage(_page - 1, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }
    private async void OnNextPageClick(object? sender, RoutedEventArgs e)
    {
        try {
            await GoToPage(_page + 1, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }
    private async void OnLastPageClick(object? sender, RoutedEventArgs e)
    {
        try {
            await GoToPage((_totalCount + ItemsPerPage - 1) / ItemsPerPage, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async Task GoToPage(int page, CancellationToken cancellationToken)
    {
        _page = Math.Max(1, page);
        await LoadProxies(showLoading: true, cancellationToken);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        StopPeriodicRefresh();
        base.OnDetachedFromVisualTree(e);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        StopPeriodicRefresh();
    }
}
