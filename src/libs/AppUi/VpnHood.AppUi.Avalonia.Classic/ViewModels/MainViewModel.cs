using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppUi.Common;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Avalonia.Classic.Resources;
using VpnHood.AppUi.Avalonia.Classic.Styles;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;
using VpnHood.AppLogic.Api.Accounts;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.AppLogic.Api.Sessions;
using VpnHood.AppLogic.Api.Settings;
using VpnHood.AppLogic.Api.Updaters;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppUi.Avalonia.Classic.ViewModels;

// What the home shows, read off the app through its API (VhApp), and shaped for the home and
// the servers page. Read again once a second, because
// the state's progress values and speeds move without an event and a paired browser has no other
// way to hear of a change, and after every action; always on the UI thread. The connect flows of
// the app live here too, and the prompts the state raises - the error dialog, the update notice,
// the review, the ad - go through the host.
public sealed class MainViewModel : INotifyPropertyChanged, IDisposable
{
    private const double Megabyte = 1_000_000;

    // about one a second, as the state is read
    private const int SpeedHistoryCount = 40;
    private static readonly TimeSpan FiveMinutes = TimeSpan.FromSeconds(299);
    private static readonly TimeSpan FifteenMinutes = TimeSpan.FromSeconds(899);

    // A read given up on, so the next beat asks again: over HTTP, a request to a peer that went away
    // waits for the client's own limit, minutes, and the clock reads one at a time.
    private static readonly TimeSpan StateReadTimeout = TimeSpan.FromSeconds(5);

    // a deleted account's follow-up, two reads of the app, which outlives its caller's cancel: this ends only a hang
    private static readonly TimeSpan DeletedAccountShowTimeout = TimeSpan.FromSeconds(30);

    private readonly DispatcherTimer _timer;
    private Task _stateRead = Task.CompletedTask;
    private int _failedStateReads;
    private IDisposable? _tvUnreachableNotice;
    private bool _disposed;
    private string? _shownErrorMessage;
    private DateTime? _shownErrorConnectTime;
    private DateTime? _ignoredSuppressTime;
    private bool _isUpdatePostponed;
    private bool _isSystemProxyClosed;
    private AppUpdateStage? _lastUpdateStage;
    private bool _isReviewShown;
    private bool _isQuickLaunchPrompted;
    private bool _isConsentPageShown;
    private bool _isRemoteAccessPasswordPrompted;
    private bool _isInternalAdShown;
    private readonly List<string> _consentPendingAccessKeys = [];

    public event PropertyChangedEventHandler? PropertyChanged;

    // the page host: where a prompt raised by a state change is shown
    public MainView? Host { get; set; }

    // the newer version told over the home
    public UpdateViewModel Update { get; } = new();

    public string AppName => VhApp.Descriptor.AppName;
    public string VersionText => $"v{VhApp.Descriptor.Version.Build}";
    public string SettingsTitle => Strings.Current.Settings.ToUpperInvariant();
    public string AutoChipText => Strings.Current.Auto.ToUpperInvariant();
    public string SplitCountriesTitle => Strings.Current.SplitCountries.ToUpperInvariant();
    public string SplitAppsTitle => Strings.Current.SplitApps.ToUpperInvariant();
    public string ProtocolTitle => Strings.Current.ProtocolTitle.ToUpperInvariant();
    public string TcpForwardingChipText => Strings.Current.Cloak.ToUpperInvariant();

    // Connect ships one server and lets the person pick a location in it; the client keeps a list of
    // servers, each with locations of its own. That one difference names the home row, fills it,
    // and decides whether the page behind it is a list of servers or of locations.
    public bool IsSingleProfileMode => VhApp.IsSingleProfileMode;
    public string ServersRowTitle => (IsSingleProfileMode ? Strings.Current.Location : Strings.Current.Server).ToUpperInvariant();
    public string ServersPageTitle => IsSingleProfileMode ? Strings.Current.Location : Strings.Current.Servers;

    // A server is added by its access key, which only a client head takes (IsAddAccessKeySupported).
    // A remote cannot type a vh: key, so on a TV the button says so and leads to the phone.
    public bool CanAddServer => VhApp.Descriptor.IsAddAccessKeySupported;
    public string AddServerText => IsTv ? Strings.Current.AddOrRemoveServers : Strings.Current.AddServer;
    public string AddServerGlyph => IsTv ? Mdi.Cellphone : Mdi.PlusCircle;

    // A TV keeps what a remote does well - connecting, picking from a list - and hands typing to a phone,
    // as a shortcut, never a gate: a store's review has the remote alone. Only a TV shows the row that does
    // so. The app's word, not the UI's - unless this UI is the phone's, driving the TV.
    public bool IsTv => VhApp.IsTvUi;

    // the drawer's door, off the TV and in a look that has the drawer; the account button in the corner, on the TV
    public bool HasDrawer => !IsTv && AppTheme.Menu == MenuKind.Drawer;
    public bool HasAccountButton => IsTv && VhApp.Descriptor.IsAccountSupported;
    public bool HasSplitAppsRow => VhApp.Descriptor.IsExcludeAppsSupported || VhApp.Descriptor.IsIncludeAppsSupported;
    public bool HasSplitCountriesRow => VhApp.Descriptor.IsSplitCountrySupported;

    // A debug field that is set shows on the version chip, and opens the developer page on the
    // first tap rather than the fifth.
    public bool HasDebugData { get; private set => Set(ref field, value); }

    // The person's choice when there is one, the device's language otherwise - the pair
    // VpnHoodApp itself resolves at every settings change.
    private Task? _cultureSwitch;

    // a language whose load failed is asked again after a pause, another at once; the first failure is logged as a
    // warning, the rest as debug
    private static readonly TimeSpan CultureRetryDelay = TimeSpan.FromSeconds(10);
    private string? _failedCultureName;
    private long _cultureRetryTime;
    private bool _isCultureSwitchFailing;

    private static CultureInfo AppCulture => VhApp.UserSettings.CultureCode is { } code
        ? CultureInfo.GetCultureInfo(code)
        : CultureInfo.GetCultureInfo(VhApp.State.SystemUiCultureInfo.Code);

    // the connection, as the circle and the button show it
    public string Phase { get; private set => Set(ref field, value); } = "none";
    public string StateText { get; private set => Set(ref field, value); } = Strings.Current.Disconnected;
    public string StateGlyph { get; private set => Set(ref field, value); } = Mdi.PowerPlugOff;
    public string UsageText { get; private set => Set(ref field, value); } = "";
    public bool HasUsage { get; private set => Set(ref field, value); }
    public string ExpireText { get; private set => Set(ref field, value); } = "";
    public bool HasExpireText { get; private set => Set(ref field, value); }
    public bool IsExpireWarning { get; private set => Set(ref field, value); }
    public double Progress { get; private set => Set(ref field, value); }
    public bool IsProgressVisible { get; private set => Set(ref field, value); }
    public bool IsConnected { get; private set => Set(ref field, value); }
    public bool IsPremiumSession { get; private set => Set(ref field, value); }
    public double SpeedsOpacity { get; private set => Set(ref field, value); }
    public string SpeedDown { get; private set => Set(ref field, value); } = "0.00";
    public string SpeedUp { get; private set => Set(ref field, value); } = "0.00";

    // the last speeds in Mbps, the newest at the end, for a home that draws them; none without a session
    public IReadOnlyList<double> SpeedDownHistory { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<double> SpeedUpHistory { get; private set => Set(ref field, value); } = [];

    // how long the session has run, "00:12:41"; empty without one
    public string SessionTimeText { get; private set => Set(ref field, value); } = "";

    // on the way to a connection or out of one
    public bool IsBusy { get; private set => Set(ref field, value); }
    public string ConnectButtonText { get; private set => Set(ref field, value); } = Strings.Current.Connect;
    public bool IsConnectEnabled { get; private set => Set(ref field, value); } = true;
    public bool IsReconnectRequired { get; private set => Set(ref field, value); }

    // the kill switch's block with no session, and whether it is kept while disconnected, which a disconnect then
    // does not lift
    public bool IsKillSwitchBlocking { get; private set => Set(ref field, value); }
    public bool IsKillSwitchLockdown { get; private set => Set(ref field, value); }

    // always on, where the app keeps it itself, stopped by the person's own disconnect: the home says so while its switch
    // still says on. A stop for an error shows that error instead
    public bool IsAlwaysOnPaused { get; private set => Set(ref field, value); }

    // a proxy the system has for its apps, which they take in a session rather than the VPN: told until the person closes
    // the notice, for this window's life
    public bool IsSystemProxyShown { get; private set => Set(ref field, value); }

    // the system bars drawn over the window, in device pixels: MainView keeps clear of them
    public int SystemBarsTopHeight { get; private set => Set(ref field, value); }
    public int SystemBarsBottomHeight { get; private set => Set(ref field, value); }

    // GoPremiumButton: the countdown of a timed session, "You are premium", or the pitch
    public bool ShowCountdown { get; private set => Set(ref field, value); }
    public string CountdownText { get; private set => Set(ref field, value); } = "";
    public string CountdownKind { get; private set => Set(ref field, value); } = "normal";
    public bool CanExtendByRewardedAd { get; private set => Set(ref field, value); }
    public bool ShowYouArePremium { get; private set => Set(ref field, value); }
    public bool ShowGoPremium { get; private set => Set(ref field, value); }

    // HomeBadge: the features in use right now
    public IReadOnlyList<FeatureBadge> Badges { get; private set => Set(ref field, value); } = [];
    public bool HasBadges { get; private set => Set(ref field, value); }

    // the home row and the page behind it: the location in connect, the server in the client
    public string ServersRowValue { get; private set => Set(ref field, value); } = Strings.Current.NoLocationSelected;
    public string? LocationFlagPath { get; private set => Set(ref field, value); }

    // the countries of the person and of their server, for a home that shows the world: none that the app doesn't know, as
    // the server's while it is left to the app and nothing is connected
    public string? PersonCountryCode { get; private set => Set(ref field, value); }
    public string? ServerCountryCode { get; private set => Set(ref field, value); }
    public bool HasLocationFlag { get; private set => Set(ref field, value); }
    public bool IsLocationAuto { get; private set => Set(ref field, value); } = true;
    public IReadOnlyList<LocationGroup> LocationGroups { get; private set => Set(ref field, value); } = [];
    public IReadOnlyList<ProfileItem> Profiles { get; private set => Set(ref field, value); } = [];

    // the other rows: the countries split, the apps split, the protocol; and the TV's corner
    public string SplitCountryText { get; private set => Set(ref field, value); } = "";
    public bool ShowSplitCountryText { get; private set => Set(ref field, value); } = true;
    public IReadOnlyList<string> SplitCountryFlags { get; private set => Set(ref field, value); } = [];
    public bool HasSplitCountryFlags { get; private set => Set(ref field, value); }
    public string SplitAppsText { get; private set => Set(ref field, value); } = "";

    // every split as one, for a home with one place for them
    public string SplitTunnelingText { get; private set => Set(ref field, value); } = "";
    public string ProtocolText { get; private set => Set(ref field, value); } = "";
    public bool IsTcpForwardingSwitchOn { get; private set => Set(ref field, value); }
    public string LanguageText { get; private set => Set(ref field, value); } = "";
    public string AccountText { get; private set => Set(ref field, value); } = "";

    // Nothing to show on the servers page but the way to add one: the NO_SERVER_AVAILABLE
    // warning, shown only where a key can be added at all.
    public bool HasNoServer { get; private set => Set(ref field, value); }
    public string NoServerText => Strings.Current.NoServerAvailable;

    public MainViewModel()
    {
        // Normal, not Background, which runs only when the UI thread is idle: an animation that keeps it
        // busy - the circle turning while connecting, on a phone with two of the app's screens open -
        // would starve the read that tells it to stop, and the page would freeze on that state. Made
        // stopped, as the overload with the callback starts it: StartPolling starts it
        _timer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick(CancellationToken.None);
        Refresh();
    }

    // whether the clock reads the app's state, as it does while the view is in a window
    internal bool IsPolling => _timer.IsEnabled;

    // The clock runs only while the view is in a window (MainView): a running clock keeps this model, and through it
    // the view and its activity, alive after the activity is gone. A start reads at once, as a window opened from the
    // tray would show the state of the app's start until the first beat, and a press meanwhile act on it. A second
    // start keeps the one clock
    internal void StartPolling()
    {
        if (_disposed || _timer.IsEnabled)
            return;

        _timer.Start();
        Tick(CancellationToken.None);
    }

    internal void StopPolling()
    {
        _timer.Stop();
    }

    // The clock's beat: one read at a time, as over HTTP a read can outlast the beat.
    private void Tick(CancellationToken cancellationToken)
    {
        if (_stateRead.IsCompleted)
            _stateRead = ReadState(cancellationToken);
    }

    // An action's last step: the state after the action. A read the clock began before the action
    // ended answers with the state before it, so it is waited out and the state read once more - a
    // page that decides on the state, as the premium code's congratulation does, must see the action.
    public async Task Reload(CancellationToken cancellationToken)
    {
        while (!_stateRead.IsCompleted)
            await _stateRead;

        _stateRead = ReadState(cancellationToken);
        await _stateRead;
    }

    // The state, read again from the app and shown. A read that fails is logged and tried again at the
    // next beat: a warning once per outage, the beat's repeats as debug - a service that is down would
    // be one a second in the system log.
    private async Task ReadState(CancellationToken cancellationToken)
    {
        if (_disposed)
            return;

        try {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(StateReadTimeout);
            await VhApp.ReloadState(timeoutCts.Token);
            _failedStateReads = 0;
            RefreshTvReach();

            // a read that ends after the view left its window shows nothing on that view
            if (!_disposed && _timer.IsEnabled)
                Refresh();
        }
        catch (Exception ex) {
            VhLogger.Instance.Log(_failedStateReads > 0 ? LogLevel.Debug : LogLevel.Warning, ex,
                "Could not read the app's state.");
            _failedStateReads++;
            RefreshTvReach();
        }
    }

    // A browser driving a TV hears from it only by asking, and when the asking fails - Done or Back on
    // the TV's Remote Access screen, the TV asleep or off the network, its app started again under a new
    // pairing - every button here does nothing. So the page says so, over everything, once two reads in
    // a row have failed (one is a blip), and carries on when a read gets through: the pairing lasts as
    // long as the app runs, so the screen opened again is all it takes.
    private void RefreshTvReach()
    {
        if (_disposed)
            return;

        var isUnreachable = VhApp.IsTvRemote && _failedStateReads >= 2;
        if (isUnreachable && _tvUnreachableNotice == null)
            _tvUnreachableNotice = Host?.TvUnreachable();
        else if (!isUnreachable && _tvUnreachableNotice != null) {
            _tvUnreachableNotice.Dispose();
            _tvUnreachableNotice = null;
        }
    }

    // The configuration - the features, the settings, the profiles - read again after an action
    // that moved it, then shown.
    public async Task ReloadInfo(CancellationToken cancellationToken)
    {
        await VhApp.ReloadInfo(cancellationToken);
        Refresh();
    }

    public void Refresh()
    {
        if (_disposed)
            return;

        // The language, asked of the app rather than of this thread: VpnHoodApp writes
        // CurrentUICulture on the thread that initializes it - here, the UI thread - so a language
        // chosen later, from the paired phone, would never reach a thread that already has its own.
        // The words come through the store's provider, which may be a web server, so a language the
        // app switched to is fetched first, and the page refreshed again when the words are here;
        // in process that is at once.
        var culture = AppCulture;
        if (Strings.Current.CultureName != culture.Name && _cultureSwitch?.IsCompleted != false &&
            (culture.Name != _failedCultureName || Environment.TickCount64 >= _cultureRetryTime))
            _cultureSwitch = SwitchCulture(culture, CancellationToken.None);

        Refresh(cultureChanged: false);
    }

    private async Task SwitchCulture(CultureInfo culture, CancellationToken cancellationToken)
    {
        try {
            var isChanged = await Strings.Current.SetCultureAsync(culture, cancellationToken);
            _failedCultureName = null;
            _isCultureSwitchFailing = false;
            if (isChanged && !_disposed)
                Refresh(cultureChanged: true);
        }
        catch (Exception ex) {
            _failedCultureName = culture.Name;
            _cultureRetryTime = Environment.TickCount64 + (long)CultureRetryDelay.TotalMilliseconds;
            VhLogger.Instance.Log(_isCultureSwitchFailing ? LogLevel.Debug : LogLevel.Warning, ex,
                "Could not load the words of the language. They are loaded again in a while. Culture: {Culture}",
                culture.Name);
            _isCultureSwitchFailing = true;
        }
    }

    // Everything the pages show, read again; with the words too, when the language changed.
    private void Refresh(bool cultureChanged)
    {
        if (cultureChanged)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(string.Empty)); // the titles

        var state = VhApp.State;
        var profile = VhApp.CurrentVpnProfileInfo;
        var connectionState = state.ConnectionState;

        // HomeConnectionInfo
        IsConnected = VhApp.IsConnected(state);
        // the circle's gold and the countdown's crown: only where the app sells premium - a Client's
        // own key is premium by its token, and Client sells nothing, and its keys come from different
        // owners whom the home must not rank (connection-options.md) - and set before the phase, so a
        // premium connect arrives in gold
        IsPremiumSession = VhApp.IsPremiumSupported && IsConnected &&
                           (VhApp.IsPremiumUser || state.SessionInfo?.IsPremiumSession == true);
        Phase = connectionState switch {
            AppConnectionState.None => "none",
            AppConnectionState.Connected => "connected",
            AppConnectionState.Unstable => "unstable",
            AppConnectionState.Waiting => "waiting",
            AppConnectionState.Disconnecting => "disconnecting",
            _ => "connecting"
        };
        // a browser driving a TV: what waits on the TV's own screen is answered there
        StateText = VhApp.IsTvRemote && connectionState is AppConnectionState.WaitingForVpnPermission or AppConnectionState.WaitingForAd
            ? Strings.Current.ContinueOnTvTitle
            : Strings.Current.ConnectionStateText(connectionState);
        IsBusy = Phase is "connecting" or "waiting" or "disconnecting";
        UsageText = IsConnected ? BandwidthUsage(state) : "";
        HasUsage = UsageText.Length > 0;
        SessionTimeText = IsConnected && state.SessionInfo is { } session ? Format.Countdown(DateTime.UtcNow - session.CreatedTime.ToUniversalTime()) : "";
        StateGlyph = connectionState switch {
            AppConnectionState.Connected => !state.CanDiagnose ? Mdi.Stethoscope : UsageText.Length > 0 ? "" : Mdi.Check,
            AppConnectionState.None => Mdi.PowerPlugOff,
            AppConnectionState.Waiting => Mdi.TimerSand,
            _ => ""
        };
        IsProgressVisible = state.StateProgress.HasValue;
        Progress = state.StateProgress ?? 0;
        RefreshExpiry(state);

        // ConnectionInfo
        SpeedsOpacity = IsConnected ? 1 : 0;
        SpeedDown = FormatSpeed(state.SessionStatus?.Speed.Received ?? 0);
        SpeedUp = FormatSpeed(state.SessionStatus?.Speed.Sent ?? 0);
        SpeedDownHistory = AddSpeed(SpeedDownHistory, state.SessionStatus?.Speed.Received);
        SpeedUpHistory = AddSpeed(SpeedUpHistory, state.SessionStatus?.Speed.Sent);

        // #connectBtn
        ConnectButtonText = state.IsDiagnosing
            ? Strings.Current.StopDiagnosing
            : connectionState switch {
                AppConnectionState.Initializing or AppConnectionState.WaitingForVpnPermission => Strings.Current.Cancel,
                AppConnectionState.Disconnecting => Strings.Current.Disconnecting,
                AppConnectionState.Diagnosing => Strings.Current.StopDiagnosing,
                AppConnectionState.None => Strings.Current.Connect,
                AppConnectionState.Updating => Strings.Current.Updating,
                _ => Strings.Current.Disconnect
            };
        IsConnectEnabled = connectionState == AppConnectionState.None || state.CanDisconnect;
        IsReconnectRequired = state.IsReconnectRequired && IsConnected;
        IsKillSwitchBlocking = state.IsKillSwitchBlocking;
        IsKillSwitchLockdown = VhApp.UserSettings.KillSwitch == KillSwitchMode.Lockdown;
        IsAlwaysOnPaused = connectionState == AppConnectionState.None &&
                           state.AlwaysOnState is { Status: AlwaysOnStatus.Stopped, Error: null };
        IsSystemProxyShown = IsConnected && !_isSystemProxyClosed && AvaloniaUiHosting.HasSystemProxy?.Invoke() == true;
        SystemBarsTopHeight = state.SystemBarsInfo.TopHeight;
        SystemBarsBottomHeight = state.SystemBarsInfo.BottomHeight;

        HasDebugData = VhApp.UserSettings.DebugData1 != null || VhApp.UserSettings.DebugData2 != null;

        RefreshPremiumButton(state);
        RefreshBadges(state);

        // ServersButton: the location in connect, the name of the chosen server in the client
        var location = state.ServerLocationInfo;
        ServersRowValue = IsSingleProfileMode
            ? location == null ? Strings.Current.NoLocationSelected
            : location.IsAuto ? Strings.Current.AutoSelect
            : LocationDisplay(CountryNames.Get(location.CountryCode, location.CountryName), location is { HasRegion: true, HasMultipleRegions: true } ? location.RegionName : null)
            : profile?.VpnProfileName ?? Strings.Current.NoServerSelected;
        IsLocationAuto = location == null || location.IsAuto;
        HasLocationFlag = !IsLocationAuto;
        LocationFlagPath = HasLocationFlag ? AppAssets.FlagPath(location?.CountryCode) : null;
        PersonCountryCode = state.ClientCountryCode;
        ServerCountryCode = HasLocationFlag ? location?.CountryCode : null;

        RefreshOtherRows(state);

        // the page behind that row, rebuilt only when a row differs: a new list every second would
        // rebuild the rows under the remote, and the focus with them
        RefreshLocations(profile, cultureChanged);
        RefreshProfiles(cultureChanged);

        RefreshPrompts(state);
    }

    // The error shown may still be in the state, as its clear is on its way. By its connect too: a diagnose that
    // repeats a failure may end with the same words before any refresh has seen the first one gone
    private bool IsErrorShown(AppState state)
    {
        return state.LastError?.Message == _shownErrorMessage && state.ConnectRequestTime == _shownErrorConnectTime;
    }

    // the access key's expiry, under the state (HomeConnectionInfo.getExpireDate): not for a
    // connect build without premium, and only while connected
    private void RefreshExpiry(AppState state)
    {
        var expiration = state.SessionInfo?.AccessInfo?.ExpirationTime;
        if ((!VhApp.IsPremiumUser && !VhApp.IsPremiumSupported) || !IsConnected || expiration == null) {
            ExpireText = "";
            HasExpireText = false;
            return;
        }
        ExpireText = $"{Strings.Current.Expire}: {Format.ShortDate(expiration.Value)}";
        HasExpireText = true;
        IsExpireWarning = (expiration.Value - DateTime.UtcNow).TotalDays <= 3;
    }

    // The countdown of a trial or a rewarded session, else the premium mark,
    // else the pitch when the profile can be upgraded
    private void RefreshPremiumButton(AppState state)
    {
        var expiration = state.SessionStatus?.SessionExpirationTime;
        ShowCountdown = !VhApp.IsPremiumUser && expiration != null && IsConnected;
        if (ShowCountdown && expiration != null) {
            var remaining = expiration.Value - DateTime.UtcNow;
            CountdownText = Format.Countdown(remaining);
            CountdownKind = remaining < FiveMinutes ? "warning" : remaining < FifteenMinutes ? "alert" : "normal";
            CanExtendByRewardedAd = state.SessionStatus?.CanExtendByRewardedAd == true;
        }
        ShowYouArePremium = !ShowCountdown && VhApp.IsPremiumSupported && VhApp.IsPremiumUser;
        ShowGoPremium = !ShowCountdown && !ShowYouArePremium && VhApp.IsPremiumSupported && state.VpnProfile?.CanGoPremium == true;
    }

    // HomeBadge: one badge per feature in use (FeatureIcons.ts)
    private void RefreshBadges(AppState state)
    {
        var badges = new List<FeatureBadge>();
        if (state.SplitTunnelingState.IsSplittingTraffic)
            badges.Add(new FeatureBadge(Mdi.CallSplit, Mdi.Web, Strings.Current.SplitTunneling, FeaturePage.SplitTunneling));
        if (VhApp.IsCustomEndpointActive(state))
            badges.Add(new FeatureBadge(Mdi.IpNetwork, null, Strings.Current.CustomEndpoint, FeaturePage.Servers));
        if (VhApp.IsDnsCustomized(state))
            badges.Add(new FeatureBadge(Mdi.Dns, null, Strings.Current.Dns, FeaturePage.Dns));
        if (state.IsProxyEndPointActive)
            badges.Add(new FeatureBadge(Mdi.Diversify, null, Strings.Current.Proxies, FeaturePage.Proxies));

        if (badges.Count != Badges.Count || badges.Where((x, i) => x != Badges[i]).Any())
            Badges = badges;
        HasBadges = badges.Count > 0;
    }

    // SplitCountryButton, the apps row, the protocol row, and the TV's corner
    private void RefreshOtherRows(AppState state)
    {
        var split = state.SplitTunnelingState;
        var excluded = split.Countries;
        var isExcludeList = split.CountryMode == SplitCountryMode.ExcludeList;
        var allowMultipleFlags = isExcludeList && excluded.Count is > 0 and < 3;
        var showMyFlag = split.CountryMode == SplitCountryMode.ExcludeMyCountry;
        SplitCountryText = AppText.SplitCountryStatusText(state);
        ShowSplitCountryText = !allowMultipleFlags || excluded.Count < 3;
        var flagCodes = allowMultipleFlags ? excluded.ToArray()
            : showMyFlag && state.ClientCountryCode != null ? [state.ClientCountryCode]
            : [];
        if (flagCodes.Length != SplitCountryFlags.Count || flagCodes.Length > 0 && !ReferenceEquals(_flagCodes, null) && !flagCodes.SequenceEqual(_flagCodes))
            SplitCountryFlags = flagCodes.Select(AppAssets.FlagPath).OfType<string>().ToArray();
        _flagCodes = flagCodes;
        HasSplitCountryFlags = SplitCountryFlags.Count > 0;

        SplitAppsText = AppText.SplitAppsStatusText();
        SplitTunnelingText = split.IsSplittingTraffic ? Strings.Current.On : Strings.Current.Off;
        ProtocolText = AppText.ProtocolTitle(VhApp.ActiveProtocol(state));
        IsTcpForwardingSwitchOn = VhApp.IsTcpForwardingSwitchOn(state);
        LanguageText = state.CurrentUiCultureInfo.NativeName;
        AccountText = VhApp.Account?.Email ?? Strings.Current.SignIn;
    }

    private string[]? _flagCodes;

    // The prompts raised off the state: the last error as a dialog, the
    // internal ad and the quick launch page, the update notice, the 'suppressed to' notice and the
    // review; and the usage-data question. Each once per occasion, so a poll never nags.
    private void RefreshPrompts(AppState state)
    {
        var host = Host;
        if (host == null)
            return;

        // Cleared from the app as it is shown: however its dialog closes - a button, Back, the app closing -
        // it does not come back at the next start. Only by a view in its window, as one out of it, which a late
        // refresh may still reach, would show it nowhere, and the next view in a window would never have it. After the
        // account's read under way, as at a start: its words depend on it, a subscription's or a code's
        if (state.LastError != null && !IsErrorShown(state) && IsPolling && !VhApp.IsAccountReloading) {
            _shownErrorMessage = state.LastError.Message;
            _shownErrorConnectTime = state.ConnectRequestTime;
            var message = ErrorMessages.For(state.LastError,
                AppErrors.Context with { HasPremiumTrialFailed = state.HasPremiumTrialFailed });

            VhApp.Api.App.ClearLastError(CancellationToken.None).Forget("Could not clear the error shown.");
            _ = host.ShowErrorMessage(message, CancellationToken.None);
        }
        else if (state.LastError == null) {
            _shownErrorMessage = null;
        }

        if (state.IsWaitingForInternalAd == true) {
            if (!_isInternalAdShown) {
                _isInternalAdShown = true;

                // the consent page the ad's page takes the place of, its terms or usage-data question, comes back once
                // the ad has ended
                if (host.CurrentPage is PrivacyPolicyView)
                    _isConsentPageShown = false;

                host.Replace(new InternalAdView(host));
            }
        }
        else {
            _isInternalAdShown = false;
            if (state.IsQuickLaunchRecommended && !_isQuickLaunchPrompted) {
                _isQuickLaunchPrompted = true;
                host.Navigate(FeaturePages.QuickLaunch(host));
            }
        }

        // a download the person started that finishes brings the notice back, Later or not: its Install
        // is theirs to press
        var updateStage = state.UpdaterStatus?.UpdateState?.Stage;
        if (updateStage == AppUpdateStage.Downloaded && _lastUpdateStage != AppUpdateStage.Downloaded)
            _isUpdatePostponed = false;
        _lastUpdateStage = updateStage;

        // held while the consent page holds the app, which the notice would cover: it shows at the first
        // refresh after Accept
        var isConsentPending = IsConsentPending(state);
        Update.Refresh(state.UpdaterStatus,
            isPrompted: state.UpdaterStatus?.Prompt == true && !_isUpdatePostponed && !isConsentPending);

        // the keys the app was opened with while the consent page held it (ImportAccessKey)
        if (!isConsentPending && _consentPendingAccessKeys.Count > 0)
            ImportConsentPendingAccessKeys(CancellationToken.None).Forget("Could not import the access keys held for the consent page.");

        if (IsConnected && state.SessionInfo?.SuppressedTo == SessionSuppressType.Other &&
            _ignoredSuppressTime != state.ConnectRequestTime && !host.IsSnackbarShown)
            host.ShowSnackbar(Strings.Current.SessionSuppressedToOther, SnackbarKind.Suppress, hasTimer: false, hasClose: true);

        if (state.UserReviewRecommended != 0 && !_isReviewShown) {
            _isReviewShown = true;
            _ = host.ShowDialog(new UserReviewDialog(host, state.UserReviewRecommended), CancellationToken.None);
        }

        // A box with no screen's page, open to its network until a password is set: asked once a load of the page, and
        // held while the consent page holds the app
        if (VhApp.Descriptor.IsRemoteAccessKept && !state.IsRemoteAccessPasswordSet && !isConsentPending &&
            !_isRemoteAccessPasswordPrompted) {
            _isRemoteAccessPasswordPrompted = true;
            _ = host.ShowDialog(new RemoteAccessPasswordDialog(isSet: false), CancellationToken.None);
        }

        // The consent page falling due while the app runs, as the usage-data question once a server tells a country where
        // the law wants a yes first, or back after the app's own ad, which took its place; at start the main view has
        // shown it already. Not while that ad waits, whose page would take its place, or whose end would take the person
        // home past it. Once answered, one that falls due later is shown again
        if (!isConsentPending)
            _isConsentPageShown = false;
        else if (!_isConsentPageShown && state.IsWaitingForInternalAd != true) {
            _isConsentPageShown = true;
            if (host.CurrentPage is not PrivacyPolicyView)
                host.Navigate(new PrivacyPolicyView(host));
        }
    }

    // Whether the consent page holds the app (PrivacyPolicyView): the terms, where the build asks for
    // them and the person has not accepted them, or the usage-data question where the law wants a yes
    // first.
    public static bool IsConsentPending(AppState state)
    {
        return (VhApp.Descriptor.IsLicenseAgreementRequired && !VhApp.UserSettings.IsLicenseAccepted) ||
               state.IsAnonymousTrackerPromptRequired;
    }

    public void IgnoreSuppressNotice()
    {
        _ignoredSuppressTime = VhApp.State.ConnectRequestTime;
    }

    public void PostponeUpdate()
    {
        _isUpdatePostponed = true;
        Update.Hide();
        VhApp.Api.App.VersionCheckPostpone(CancellationToken.None).Forget("Could not postpone the update notice.");
    }

    // The drawer's "Check for update": the person asked, so the check always answers, and an update's
    // notice shows even after Later. An update the store has shows in the store's own screen.
    public async Task CheckForUpdate(CancellationToken cancellationToken)
    {
        _isUpdatePostponed = false;
        var result = await VhApp.Api.App.VersionCheck(cancellationToken);
        if (result == VersionCheckResult.Latest)
            Host?.ShowSnackbar(Strings.Current.VersionIsLatest);
        else if (result == VersionCheckResult.Failed)
            Host?.ShowSnackbar(Strings.Current.VersionCheckFailed, SnackbarKind.Warning);
    }

    public void ReviewShown()
    {
        _isReviewShown = false;
    }

    private void RefreshLocations(VpnProfileInfo? profile, bool cultureChanged)
    {
        // the client's locations live in its servers' cards, one list per server
        var groups = IsSingleProfileMode ? BuildGroups(profile, isNested: false, isActiveProfile: true) : [];
        if (!cultureChanged && groups.Count == LocationGroups.Count &&
            !groups.Where((x, i) => !x.SameAs(LocationGroups[i])).Any())
            return;

        foreach (var group in groups) {
            var previous = LocationGroups.FirstOrDefault(x => x.Title == group.Title);
            if (previous != null)
                group.IsExpanded = previous.IsExpanded;
        }
        LocationGroups = groups;
    }

    private void RefreshProfiles(bool cultureChanged)
    {
        IReadOnlyList<VpnProfileInfo> infos = IsSingleProfileMode ? [] : ProfileInfos();
        HasNoServer = !IsSingleProfileMode && CanAddServer && infos.Count == 0;
        var profiles = BuildProfiles(infos);
        if (!cultureChanged && profiles.Count == Profiles.Count &&
            !profiles.Where((x, i) => !x.SameAs(Profiles[i])).Any())
            return;

        foreach (var item in profiles) {
            var previous = Profiles.FirstOrDefault(x => x.VpnProfileId == item.VpnProfileId);
            if (previous != null)
                item.IsExpanded = previous.IsExpanded;
        }
        Profiles = profiles;
    }

    public IReadOnlyList<VpnProfileInfo> ProfileInfos()
    {
        return VhApp.VpnProfileInfos;
    }

    // Every server the app holds, the one it is set to marked, each
    // opened when it is that one or has a single location - nothing to open.
    private static IReadOnlyList<ProfileItem> BuildProfiles(IReadOnlyList<VpnProfileInfo> infos)
    {
        var currentId = VhApp.CurrentVpnProfileInfo?.VpnProfileId;
        return infos
            .Select(x => {
                var isSingleLocation = x.LocationInfos.Count < 2;
                var isActive = x.VpnProfileId == currentId;
                return new ProfileItem {
                    VpnProfileId = x.VpnProfileId,
                    Name = x.VpnProfileName,
                    IsActive = isActive,
                    IsSingleLocation = isSingleLocation,
                    IsBuiltIn = x.IsBuiltIn,
                    SupportIdText = $"SID:{x.SupportId}",
                    HostName = x.HostNames.FirstOrDefault() ?? "",
                    HasCustomEndpoint = x is { IsCustomServerEndpointsEnabled: true, CustomServerEndpoints.Length: > 0 },
                    CollapsedFlags = CollapsedFlags(x),
                    MoreLocationCount = Math.Max(0, LocationCount(x) - ProfileItem.CollapsedFlagCount),
                    Groups = BuildGroups(x, isNested: true, isActiveProfile: isActive),
                    IsExpanded = isActive || isSingleLocation
                };
            }).ToArray();
    }

    // The first flags of a closed server, the fastest choice as the earth
    private static IReadOnlyList<CollapsedFlag> CollapsedFlags(VpnProfileInfo profile)
    {
        return profile.LocationInfos
            .Take(ProfileItem.CollapsedFlagCount + 1)
            .Where(x => !x.IsNestedCountry)
            .Select(x => new CollapsedFlag(VhApp.IsLocationAutoSelected(x.CountryCode) ? null : x.CountryCode))
            .ToArray();
    }

    // Util.calcLocationCount: the countries, without the automatic choice and the regions
    private static int LocationCount(VpnProfileInfo profile)
    {
        return profile.LocationInfos.Count(x => x.CountryCode != "*" && !x.IsNestedCountry);
    }

    // "United States (California)", abbreviated "USA (California)"
    private static string LocationDisplay(string countryName, string? regionName)
    {
        var text = regionName == null ? countryName : $"{countryName} ({regionName})";
        return text.Replace("United States (", "USA (");
    }

    // (bytes/s * 10) / 1e6 with two decimals
    private static string FormatSpeed(long bytesPerSecond)
    {
        return ToMbps(bytesPerSecond).ToString("0.00", CultureInfo.InvariantCulture);
    }

    private static double ToMbps(long bytesPerSecond)
    {
        return bytesPerSecond * 10 / Megabyte;
    }

    private static IReadOnlyList<double> AddSpeed(IReadOnlyList<double> history, long? bytesPerSecond)
    {
        if (bytesPerSecond is not { } speed)
            return history.Count == 0 ? history : [];

        return history.Skip(history.Count - SpeedHistoryCount + 1).Append(ToMbps(speed)).ToArray();
    }

    // "12MB of 1GB" for a session with a traffic cap; empty otherwise
    private static string BandwidthUsage(AppState state)
    {
        var max = state.SessionInfo?.AccessInfo?.MaxTotalTraffic ?? 0;
        if (max <= 0 || state.SessionStatus == null)
            return "";
        var traffic = state.SessionStatus.SessionTraffic;
        return $"{Format.TrafficTight(traffic.Sent + traffic.Received)} {Strings.Current.Of} {Format.TrafficTight(max)}";
    }

    // Free and Premium cards when the profile has both and the person is
    // not premium; only the premium rows when the person is; one card of everything otherwise.
    // In an app that sells no premium too: the one premium mark it shows, since it compares a key's
    // locations only with each other, and a free key's premium location fails without an ad
    // (connection-options.md).
    private static IReadOnlyList<LocationGroup> BuildGroups(VpnProfileInfo? profile, bool isNested, bool isActiveProfile)
    {
        if (profile == null)
            return [];

        var isPremiumSupported = VhApp.Descriptor.Premium != null;
        var isPremiumUser = profile.IsPremium;
        var all = profile.LocationInfos;
        var free = all.Where(x => x.Options.HasFree).ToArray();
        var premium = all.Where(x => x.Options.HasPremium).ToArray();
        var hasGroups = free.Length > 0 && premium.Length > 0;
        var showGroups = hasGroups && (!isPremiumSupported || !isPremiumUser);
        var selected = profile.SelectedLocationInfo?.ServerLocation;

        LocationGroup Group(string title, bool isPremiumGroup, IEnumerable<ServerLocationItem> locations)
        {
            return new LocationGroup {
                Title = title,
                IsPremium = isPremiumGroup,
                IsNested = isNested,
                Items = locations.Select(x => new LocationItem(
                    VpnProfileId: profile.VpnProfileId,
                    ServerLocation: x.ServerLocation,
                    CountryCode: x.CountryCode,
                    CountryName: x.CountryName,
                    RegionName: x.RegionName,
                    IsNested: x.IsNestedCountry,
                    IsAuto: x.IsAuto,
                    // only under the server the app is set to: another server's own choice is not
                    // where this app is going
                    IsActive: isActiveProfile && x.ServerLocation == selected &&
                              profile.IsPremiumLocationSelected == isPremiumGroup,
                    IsPremiumGroup: isPremiumGroup,
                    HasUnblockable: x.Options.HasUnblockable && isPremiumGroup,
                    ShowCrown: isPremiumGroup && !isPremiumUser)).ToArray()
            };
        }

        if (showGroups)
            return [Group(Strings.Current.FreeLocations, false, free), Group(Strings.Current.PremiumLocations, true, premium)];
        if (hasGroups)
            return [Group("", true, premium)];
        return [Group("", premium.Length > 0, all)];
    }

    // ---- connecting ----

    private long _lastConnectPress = Environment.TickCount64 - 1000;

    // Connect, or disconnect: the one button's two meanings, decided by the app's own flags - with
    // a guard against a double press.
    public async Task ToggleConnect(CancellationToken cancellationToken)
    {
        if (_lastConnectPress >= Environment.TickCount64 - 1000)
            return;
        _lastConnectPress = Environment.TickCount64;

        var state = VhApp.State;
        if (state.CanDisconnect) {
            await Disconnect(cancellationToken);
            return;
        }
        if (state.CanConnect)
            await ConnectWithCurrentProfile(cancellationToken);
    }

    // Quick Launch - the Windows Store edition's entry of its own in Start: the button's connect, with the chosen
    // server, decided on a fresh state; nothing when the app is connected or on its way.
    public async Task QuickLaunch(CancellationToken cancellationToken)
    {
        await Reload(cancellationToken);
        if (VhApp.State.CanConnect)
            await ConnectWithCurrentProfile(cancellationToken);
    }

    // a failure goes to the caller, which shows it: logged here alone, a disconnect that failed looked done
    public async Task Disconnect(CancellationToken cancellationToken)
    {
        try {
            await VhApp.Api.App.Disconnect(cancellationToken);
        }
        finally {
            await Reload(cancellationToken);
        }
    }

    // ConnectManager.connectWithCurrentProfile: no server chosen yet opens the servers page
    public async Task ConnectWithCurrentProfile(CancellationToken cancellationToken)
    {
        if (VhApp.VpnProfileId is not { } profileId) {
            Host?.Navigate(new LocationsView(this, Host));
            return;
        }
        await ConnectWithProfile(profileId, cancellationToken);
    }

    // ConnectManager.connectWithProfile: the server's own choice of location and side, a premium
    // person always on the premium side of the automatic choice
    public async Task ConnectWithProfile(Guid vpnProfileId, CancellationToken cancellationToken)
    {
        var info = VhApp.FindVpnProfileInfo(vpnProfileId);
        var selected = info?.SelectedLocationInfo;
        var serverLocation = selected?.ServerLocation;
        var isPremium = (info?.IsPremiumLocationSelected ?? false) || selected?.Options is { HasPremium: true, HasFree: false };
        if (selected?.Options is { HasPremium: false, HasFree: true }) isPremium = false;

        // to the premium side only where the profile has one: a premium key with no premium location lost the
        // person's chosen location to the automatic choice, and the connect saved that
        if (VhApp.IsPremiumUser && !isPremium && info?.LocationInfos.Any(x => x.Options.HasPremium) == true) {
            isPremium = true;
            serverLocation = null;
        }

        await ConnectWith(new ConnectRequest(vpnProfileId, serverLocation, isPremium, ConnectPlanId.Normal),
            cancellationToken);
    }

    // ConnectManager.connectWithLocation: the promote page first when the location asks to be
    // asked, and the connect only when it does not.
    public async Task ConnectWith(ConnectRequest request, CancellationToken cancellationToken)
    {
        if (request.ServerLocation != null && ShowPromoteIfNeeded(request))
            return;

        await Connect(request, cancellationToken);
    }

    // The connect itself, with nobody asked anything, and the profile's choice written. The promote
    // page calls THIS and not ConnectWith: the person standing on that page has just answered the
    // question, so asking it again would put the same page in front of them for ever.
    public async Task Connect(ConnectRequest request, CancellationToken cancellationToken)
    {
        if (request.GoToHome)
            Host?.GoHome();

        try {
            var api = VhApp.Api;
            var connect = api.App.Connect(request.VpnProfileId, request.ServerLocation, request.PlanId, cancellationToken);

            // the profile's choice, while the connect runs. No settings save: the app's connect makes the
            // profile the one it is set to, and a save would send the settings to a VPN service still making
            // its connection
            await api.VpnProfiles.Update(request.VpnProfileId, new VpnProfileUpdateParams {
                IsPremiumLocationSelected = new Patch<bool>(request.IsPremium),
                SelectedLocation = new Patch<string?>(request.ServerLocation)
            }, cancellationToken);

            await connect;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not connect.");
        }
        finally {
            await Reload(cancellationToken);
        }
    }

    // ConnectManager.showPromoteDialog: a location whose policy wants the person asked - an ad, a
    // trial, a purchase - gets the promote page instead of a connect
    private bool ShowPromoteIfNeeded(ConnectRequest request)
    {
        var host = Host;
        if (host == null)
            return false;
        var info = VhApp.FindVpnProfileInfo(request.VpnProfileId);
        var options = info?.LocationInfos.FirstOrDefault(x => x.ServerLocation == request.ServerLocation)?.Options;
        if (options?.Prompt != true)
            return false;
        host.Navigate(new PromoteView(host, request.VpnProfileId, request.ServerLocation ?? "", request.IsPremium));
        return true;
    }

    // a location chosen in the list (LocationListItem.internalConnect)
    public async Task ConnectTo(LocationItem location, CancellationToken cancellationToken)
    {
        await ConnectWith(new ConnectRequest(location.VpnProfileId, location.ServerLocation, location.IsPremiumGroup,
            ConnectPlanId.Normal), cancellationToken);
    }

    // a server chosen in the list, or one just added by its key
    public async Task ConnectToProfile(Guid vpnProfileId, CancellationToken cancellationToken)
    {
        await ConnectWithProfile(vpnProfileId, cancellationToken);
    }

    // vpnProfileId: null for the chosen server
    public async Task Diagnose(Guid? vpnProfileId, CancellationToken cancellationToken)
    {
        try {
            await VhApp.Api.App.Diagnose(vpnProfileId, cancellationToken);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "The diagnosis failed.");
        }
        finally {
            await Reload(cancellationToken);
        }
    }

    // ReconnectRequiredAlert: a fresh session on the same server
    public async Task Reconnect(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested(); // the stop below honours no token
        // A failed disconnect goes on to the connect, which ends what is left of the session itself, as it did while
        // Disconnect swallowed every failure; stopping there left the person disconnected, behind a block that stayed.
        try {
            await Disconnect(cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested) {
            // a canceled reconnect stops here: its connect opened the servers page before it read the token
            VhLogger.Instance.LogWarning(ex, "Could not disconnect before the reconnect; connecting all the same.");
        }

        cancellationToken.ThrowIfCancellationRequested(); // the connect opened the servers page before it read it
        await ConnectWithCurrentProfile(cancellationToken);
    }

    public async Task ClearReconnectRequired(CancellationToken cancellationToken)
    {
        await VhApp.Api.App.ClearReconnectRequired(cancellationToken);
        IsReconnectRequired = false;
    }

    // the system proxy's notice read: not again while this window lives
    public void CloseSystemProxyNotice()
    {
        _isSystemProxyClosed = true;
        IsSystemProxyShown = false;
    }

    // A server the person typed the key of. The key is the app's to judge: an unreadable one throws,
    // and the page that called this says so (INVALID_ACCESS_KEY_FORMAT).
    public async Task<Guid> AddAccessKey(string accessKey, CancellationToken cancellationToken)
    {
        var profile = await VhApp.Api.VpnProfiles.AddByAccessKey(accessKey, cancellationToken);
        await ReloadInfo(cancellationToken);
        return profile.VpnProfileId;
    }

    // A key the OS opened the app with - a link, or a file mailed on by an admin: its server becomes the chosen one,
    // and the snackbar says it was added or updated, or that the key could not be read. While the consent page holds
    // the app the key waits, as the update notice does: nothing is added before the person accepts the terms, and
    // the page would hide the message. It is added at the first refresh after Accept (RefreshPrompts), in memory
    // only: an app closed on the page drops it, and the link opens it again. A head that takes no keys keeps none.
    public async Task ImportAccessKey(string accessKey, CancellationToken cancellationToken)
    {
        if (!CanAddServer) {
            ShowKeysNotTaken();
            return;
        }

        if (IsConsentPending(VhApp.State)) {
            _consentPendingAccessKeys.Add(accessKey);
            return;
        }

        try {
            await AddAndChooseAccessKey(accessKey, cancellationToken);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not import the access key the app was opened with.");
            Host?.ShowSnackbar(Strings.Current.MsgCantReadAccessKey, SnackbarKind.Warning);
        }
    }

    // The same for the file itself, as iOS hands it over: read at once, while the file is ours to read, and one it
    // cannot read is said as a key it cannot. A head that takes no keys opens no file, whatever it holds.
    public async Task ImportAccessKeyFile(IStorageFile file, CancellationToken cancellationToken)
    {
        if (!CanAddServer) {
            ShowKeysNotTaken();
            return;
        }

        try {
            await using var stream = await file.OpenReadAsync();
            using var reader = new StreamReader(stream);
            await ImportAccessKey(await reader.ReadToEndAsync(cancellationToken), cancellationToken);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not import the access key file the app was opened with.");
            Host?.ShowSnackbar(Strings.Current.MsgCantReadAccessKey, SnackbarKind.Warning);
        }
    }

    // one by one, so each message follows its own add
    private async Task ImportConsentPendingAccessKeys(CancellationToken cancellationToken)
    {
        var accessKeys = _consentPendingAccessKeys.ToArray();
        _consentPendingAccessKeys.Clear();
        foreach (var accessKey in accessKeys)
            await ImportAccessKey(accessKey, cancellationToken);
    }

    // A head that takes no keys says so of the file: it holds nothing a key could be added to.
    private void ShowKeysNotTaken()
    {
        Host?.ShowSnackbar(Strings.Current.MsgUnsupportedContent, SnackbarKind.Warning);
    }

    private async Task AddAndChooseAccessKey(string accessKey, CancellationToken cancellationToken)
    {
        // the profiles before the add, which a configuration read during it would already show
        var knownIds = VhApp.VpnProfileInfos.Select(x => x.VpnProfileId).ToArray();
        var profile = await VhApp.Api.VpnProfiles.AddByAccessKey(accessKey.Trim(), cancellationToken);
        var isNew = !knownIds.Contains(profile.VpnProfileId);

        var userSettings = VhApp.UserSettings;
        userSettings.VpnProfileId = profile.VpnProfileId;
        await VhApp.SaveUserSettings(userSettings, cancellationToken);
        await ReloadInfo(cancellationToken);

        var message = isNew ? Strings.Current.MsgAccessKeyAdded : Strings.Current.MsgAccessKeyUpdated;
        Host?.ShowSnackbar(string.Format(CultureInfo.CurrentCulture, message, profile.VpnProfileName));
    }

    // Why the servers row leads nowhere, when it does: a head that takes no keys can hold nothing
    // to choose between: this says so and stays home.
    public string? ServersUnreachableReason()
    {
        if (CanAddServer)
            return null;

        var profiles = VhApp.VpnProfileInfos;
        if (profiles.Count == 0)
            return Strings.Current.NoVpnProfileAvailable;

        return profiles is [{ LocationInfos.Count: < 2 }]
            ? Strings.Current.NoAdditionalLocationAvailable
            : null;
    }

    // ---- the account ----

    // The store's sign-in. Its sheet is the device's own; the loading dialog covers the wait.
    // Cancelled silently, unless a purchase was waiting on it.
    public async Task SignIn(bool onPurchase, CancellationToken cancellationToken)
    {
        var host = Host ?? throw new InvalidOperationException("The main view is not attached.");
        if (!VhApp.Descriptor.IsAccountSupported)
            throw new InvalidOperationException("Account service is not available.");
        var providerId = VhApp.PrimaryProviderId ?? throw new InvalidOperationException("This build reports no sign-in method.");
        if (await SignInWithStore(host, providerId, onPurchase, cancellationToken) is not { } dialog)
            return;

        await host.ShowDialog(dialog, cancellationToken);
        if (onPurchase && VhApp.Account == null)
            throw new Exception(Strings.Current.SignInCanceledByUser);
    }

    // The dialog where the sign-in goes on, or null where nothing is left to do: for the account's second factor, or for the other
    // ways in, where the account website doesn't take the store's provider from this app.
    private async Task<SignInDialog?> SignInWithStore(MainView host, string providerId, bool onPurchase,
        CancellationToken cancellationToken)
    {
        using var loading = host.LoadingOnDevice();
        try {
            var result = await SignInOutsideForm(host, new SignInOptions { ProviderId = providerId }, cancellationToken);
            if (result.State != SignInState.SignedIn)
                return SignInDialog.CreateForSecondFactor(host);

            await AfterSignedIn(onPurchase, cancellationToken);
            return null;
        }
        catch (Exception ex) {
            // the failure's own name, whether it was thrown here or reported over the API
            var name = ex.ToApiError().TypeName;
            if (name == nameof(TaskCanceledException) || name == nameof(OperationCanceledException)) {
                if (onPurchase)
                    throw new Exception(Strings.Current.SignInCanceledByUser);
                return null;
            }
            if (name == nameof(NotSupportedException) && !ex.ToApiError().Data.ContainsKey("Code"))
                return new SignInDialog(host);
            if (name == "AuthenticationException")
                throw new Exception(Strings.Current.SignInFailedMsg);
            if (name == nameof(HttpRequestException) && ex.Message.Contains("400"))
                throw new Exception(Strings.Current.LoginConnectionErrorMsg);
            throw;
        }
    }

    // the portal's own email and password; a second factor comes back as a challenge
    public async Task<SignInResult> SignInWithPassword(string email, string password,
        CancellationToken cancellationToken)
    {
        var result = await VhApp.Api.Account.SignIn(
            new SignInOptions { ProviderId = "password", UserName = email, Password = password }, cancellationToken);
        if (result.State == SignInState.SignedIn)
            await AfterSignedIn(false, cancellationToken);
        return result;
    }

    // Another provider's than the store's, which the dialog waits for: the account website's page, or an identity provider's
    // sign-in by way of it; begun here, or by an earlier page of this UI's that had left for that one. The cancel ends the sign-in.
    // A second factor comes back as a challenge, as after a password.
    public async Task<SignInResult> SignInWithProvider(SignInOptions signInOptions, CancellationToken cancellationToken)
    {
        var host = Host ?? throw new InvalidOperationException("The main view is not attached.");
        var result = await SignInOutsideForm(host, signInOptions, cancellationToken);
        if (result.State == SignInState.SignedIn)
            await AfterSignedIn(false, cancellationToken);
        return result;
    }

    // The app has its provider's sheet or page over itself, and answers once it is done; but on a computer the page opens in
    // the browser from here, and each wait for it lasts a minute (SignInState.PageRequired), by the address of this very page.
    // In the browser of another device, as a paired phone's, the page takes this one's place, and leads back to a new one
    // (AvaloniaUiHosting.ReturnedUrl).
    private static async Task<SignInResult> SignInOutsideForm(MainView host, SignInOptions signInOptions, CancellationToken cancellationToken)
    {
        var result = await VhApp.Api.Account.SignIn(signInOptions, cancellationToken);
        if (result.PageUrl != null && VhApp.IsRemote && AvaloniaUiHosting.LeavePage is { } leavePage) {
            leavePage(result.PageUrl);
            await Task.Delay(Timeout.Infinite, cancellationToken);
        }

        if (result.PageUrl is { } pageUrl && !await host.TryOpenInBrowser(pageUrl, cancellationToken))
            throw new Exception(Strings.Current.BrowserNotOpenedMsg);

        while (result.State == SignInState.PageRequired)
            result = await VhApp.Api.Account.SignIn(signInOptions with { PageUrl = result.PageUrl }, cancellationToken);

        return result;
    }

    public async Task<SignInResult> CompleteSignInChallenge(string code, CancellationToken cancellationToken)
    {
        var result = await VhApp.Api.Account.SignIn(
            new SignInOptions { ProviderId = "password", TwoFactorCode = code }, cancellationToken);
        if (result.State == SignInState.SignedIn)
            await AfterSignedIn(false, cancellationToken);
        return result;
    }

    private async Task AfterSignedIn(bool onPurchase, CancellationToken cancellationToken)
    {
        await VhApp.LoadAccount(false, cancellationToken);
        await ReloadInfo(cancellationToken);
        // sign-in is otherwise silent; a purchase confirms itself
        if (!onPurchase && VhApp.Account?.Email is { } email)
            Host?.ShowSnackbar(Strings.Current.SignedInAsX(email));
    }

    public async Task SignOut(CancellationToken cancellationToken)
    {
        var host = Host ?? throw new InvalidOperationException("The main view is not attached.");
        if (!await host.Confirm(Strings.Current.ConfirmSignOutTitle, Strings.Current.ConfirmSignOutDesc, cancellationToken))
            return;

        using var loading = host.Loading();
        await VhApp.Api.Account.SignOut(cancellationToken);
        await VhApp.LoadAccount(false, cancellationToken);
        await ReloadInfo(cancellationToken);
        host.GoHome();
    }

    // Permanent, and confirmed by the caller; the tunnel goes with a premium the account paid for. The account is gone
    // whatever the disconnect does: the view follows it under no caller's cancel, and where the disconnect failed, its
    // failure is the one the caller hears
    public async Task DeleteAccount(CancellationToken cancellationToken)
    {
        var host = Host ?? throw new InvalidOperationException("The main view is not attached.");
        using var loading = host.Loading();
        await VhApp.Api.Account.Delete(cancellationToken);
        try {
            if (IsConnected)
                await VhApp.Api.App.Disconnect(cancellationToken);
        }
        catch {
            await VhInvoker.TryInvokeAsync("show the deleted account", LogLevel.Warning, () => ShowDeletedAccount(host));
            throw;
        }

        await ShowDeletedAccount(host);
    }

    private async Task ShowDeletedAccount(MainView host)
    {
        using var timeoutCts = new CancellationTokenSource(DeletedAccountShowTimeout);
        await VhApp.LoadAccount(false, timeoutCts.Token);
        await ReloadInfo(timeoutCts.Token);
        host.GoHome();
    }

    // signed out only (keyring plan §7): the device's copy is the only one there is
    public async Task RemovePremiumCode(CancellationToken cancellationToken)
    {
        var host = Host ?? throw new InvalidOperationException("The main view is not attached.");
        var profile = VhApp.State.VpnProfile ?? throw new InvalidOperationException("Could not find the profile in the state for remove premium code.");
        if (!profile.HasAccessCode)
            throw new InvalidOperationException("The profile does not have a premium code.");

        using var loading = host.Loading();
        if (IsConnected)
            await VhApp.Api.App.Disconnect(cancellationToken);
        await VhApp.Api.VpnProfiles.Update(profile.VpnProfileId, new VpnProfileUpdateParams {
            AccessCode = new Patch<string?>(null)
        }, cancellationToken);
        await ReloadInfo(cancellationToken);
    }

    private void Set<T>(ref T field, T value, [CallerMemberName] string? name = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
            return;
        field = value;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(name));
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        _timer.Stop();
    }
}
