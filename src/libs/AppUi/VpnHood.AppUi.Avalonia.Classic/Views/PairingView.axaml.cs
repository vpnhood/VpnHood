using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppUi.Common;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Avalonia.Classic.Views.Dialogs;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

// This page owns the listener the phone dials into: it starts it on arrival and stops it on the way
// out, whichever way that is (Done, Back, the host tearing the view down), and polls the presence
// list every two seconds while it is shown.
public partial class PairingView : UserControl, IPage, IDisposable
{
    private readonly MainView _host;
    private readonly DispatcherTimer _timer;
    private bool _isAlwaysOn;
    private bool _isRefreshFailing;
    private bool _disposed;

    // what the page was opened for, and who was signed in then: a sign-in from the phone shows in its place (ShowHint)
    private readonly string? _hint;
    private readonly string? _userId = VhApp.Account?.UserId;

    // the start's failure, shown until the host has an address: one that bound nothing binds by itself once it can
    private string? _startError;

    // the number of the newest page's start: a page that went stops again only where no newer page started since
    private static int _lastStartNumber;

    // The hint is what the page shows when it was opened for a job a remote cannot do -
    // adding a server, say: it names the page to open on the phone (RemoteAccessHint).
    public PairingView(MainView host, string? hint = null)
    {
        _host = host;
        _hint = hint;
        InitializeComponent();
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(2), DispatcherPriority.Background,
            (_, _) => _ = Refresh(CancellationToken.None));
        RemoteAccessDescText.Text = Strings.Current.RemoteAccessDesc(VhApp.Descriptor.AppName);
        LocalNetworkText.Text = Strings.Current.RemoteAccessLocalNetworkNotAllowed(VhApp.Descriptor.AppName);
        AddressText.Text = Strings.Current.RemoteAccessStarting;
        ShowHint();
    }

    public void FocusDefault()
    {
        DoneButton.LandFocus();
    }

    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        _ = Start(CancellationToken.None);
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        Dispose();
        base.OnDetachedFromVisualTree(e);
    }

    private async Task Start(CancellationToken cancellationToken)
    {
        var startNumber = Interlocked.Increment(ref _lastStartNumber);
        try {
            var state = await VhApp.Api.App.StartRemoteAccess(cancellationToken);
            Apply(state);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not start remote access.");
            _startError = ex.Message;
            AddressText.Text = ex.Message;
        }
        finally {
            // polled whether or not the start bound: the host binds a start that bound nothing, as with no LAN yet,
            // once it can, and the page then shows its address, where it kept the error for good
            if (!_disposed)
                _timer.Start();
            else if (startNumber == Volatile.Read(ref _lastStartNumber))
                StopAgain();
        }
    }

    // The page went while its start ran, as Back during the first open's unpacking: the start bound and kept the
    // screen on after the page's stop, with nobody left to stop it. Not where a newer page started meanwhile, whose
    // session the stop would end. An always-on host takes no stop.
    private static void StopAgain()
    {
        VhApp.Api.App.StopRemoteAccess(CancellationToken.None).Forget("Could not stop remote access.");
    }

    private async Task Refresh(CancellationToken cancellationToken)
    {
        if (_disposed)
            return;
        try {
            Apply(await VhApp.Api.App.GetRemoteAccess(cancellationToken));
            _isRefreshFailing = false;
        }
        catch (Exception ex) {
            // a warning once per outage; the timer's repeats as debug
            VhLogger.Instance.Log(_isRefreshFailing ? LogLevel.Debug : LogLevel.Warning, ex,
                "Could not refresh remote access.");
            _isRefreshFailing = true;
        }
    }

    private void Apply(RemoteAccessState state)
    {
        _isAlwaysOn = state.IsAlwaysOn;
        var url = state.Urls.FirstOrDefault();
        if (url != null)
            _startError = null;

        // the remote's ring goes to the button the page now needs; the poll keeps it there while nothing changes
        var isLocalNetworkBlocked = !state.IsLocalNetworkAllowed;
        if (isLocalNetworkBlocked && !LocalNetworkPanel.IsVisible)
            AllowLocalNetworkButton.LandFocus();
        LocalNetworkPanel.IsVisible = isLocalNetworkBlocked;
        QrBorder.IsVisible = !isLocalNetworkBlocked;
        AddressText.IsVisible = !isLocalNetworkBlocked;

        Qr.Text = url?.AbsoluteUri;
        AddressText.Text = url == null
            ? _startError ?? Strings.Current.RemoteAccessStarting
            : string.Join("\n", state.Urls.Select(x => x.AbsoluteUri));
        ShowHint();
        ConnectedText.Text = state.ConnectedDevices.Length == 0
            ? Strings.Current.RemoteAccessNoDevice
            : Strings.Current.RemoteAccessConnectedFrom(string.Join(", ", state.ConnectedDevices.Select(x => x.ToString())));
    }

    // where to do it on the phone, and then whose account the phone put on this device
    private void ShowHint()
    {
        HintText.Text = VhApp.Account is { Email: { } email } account && account.UserId != _userId
            ? Strings.Current.SignedInAsX(email)
            : _hint;

        HintText.IsVisible = HintText.Text != null;
    }

    // the system's question, or the app's settings page where it no longer asks; the page shows the address once the
    // answer lets the network in
    private async void OnAllowLocalNetworkClick(object? sender, RoutedEventArgs e)
    {
        try {
            await VhApp.Api.Intents.RequestLocalNetwork(openSettings: true, CancellationToken.None);
            await Refresh(CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private void OnHelpClick(object? sender, RoutedEventArgs e)
    {
        _ = _host.ShowDialog(new PairingHelpDialog(), CancellationToken.None);
    }

    private void OnDoneClick(object? sender, RoutedEventArgs e)
    {
        _host.GoBack();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        _timer.Stop();

        // a developer's always-on listener is nobody's to stop
        if (_isAlwaysOn)
            return;
        try {
            VhApp.Api.App.StopRemoteAccess(CancellationToken.None).Forget("Could not stop remote access.");
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not stop remote access.");
        }
    }
}
