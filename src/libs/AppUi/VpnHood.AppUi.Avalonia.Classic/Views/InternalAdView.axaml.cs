using Avalonia;
using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Microsoft.Extensions.Logging;
using VpnHood.AppUi.Common;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppLogic.Api.Ads;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppUi.Avalonia.Classic.Views;

public partial class InternalAdView : UserControl, IPage, ILeaveGuard, IDisposable
{
    private const int AdSeconds = 10;

    // Google Play lets no full-screen ad go on for 15 seconds with no way to close it (its Ads policy, "Better Ads
    // Experiences"): a second less, as the video takes a moment to start
    private static readonly TimeSpan VideoSkipOffset = TimeSpan.FromSeconds(14);

    private readonly MainView _host;
    private readonly DispatcherTimer _timer;
    private readonly CancellationTokenSource _lifetimeCancellationTokenSource = new();
    private int _remaining = AdSeconds;
    private bool _isDismissed;

    public InternalAdView(MainView host)
    {
        _host = host;
        InitializeComponent();
        _timer = new DispatcherTimer(TimeSpan.FromSeconds(1), DispatcherPriority.Background, (_, _) => Tick());
        _timer.Start();
        ShowRemaining();

        // once the page is in place, as the video's end replaces it; the token taken now, as the page may go first
        var cancellationToken = _lifetimeCancellationTokenSource.Token;
        Dispatcher.UIThread.Post(() => _ = RunVideo(cancellationToken));
    }

    // the page follows the ad: one the app has ended, as a disconnect does, takes its page home
    protected override void OnAttachedToVisualTree(VisualTreeAttachmentEventArgs e)
    {
        base.OnAttachedToVisualTree(e);
        VhApp.StateReloaded += VhApp_StateReloaded;
    }

    protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
    {
        VhApp.StateReloaded -= VhApp_StateReloaded;
        base.OnDetachedFromVisualTree(e);
    }

    private void VhApp_StateReloaded(object? sender, EventArgs e)
    {
        Dispatcher.UIThread.Post(() => {
            if (_isDismissed || VhApp.State.IsWaitingForInternalAd == true)
                return;

            _isDismissed = true;
            _host.GoHome();
        });
    }

    public void FocusDefault()
    {
        CountButton.LandFocus();
    }

    // The page holds the leave until the ad has run - a debug build is let out. Left by Back then, the page closes the
    // ad, or the session would wait for it with no page
    public async Task<bool> CanLeave(CancellationToken cancellationToken)
    {
        if (_isDismissed)
            return true;

        if (_remaining > 0 && !VhApp.Descriptor.IsDebugMode)
            return false;

        // a close that failed keeps the page, so Back or Close can try again: gone, it would leave the ad waiting
        try {
            await VhApp.Api.App.InternalAdDismiss(ShowAdResult.Closed, cancellationToken);
            _isDismissed = true;
            return true;
        }
        catch (Exception ex) {
            await this.ReportError(ex, cancellationToken);
            return false;
        }
    }

    // the countdown's second; a test runs it, as Avalonia's headless session has no clock for the timer
    internal void Tick()
    {
        if (_remaining > 0)
            _remaining--;
        ShowRemaining();
    }

    private void ShowRemaining()
    {
        var done = _remaining <= 0;
        CountButton.Content = done ? Strings.Current.Close : _remaining.ToString();
        CloseButton.IsEnabled = done;
        LearnMoreButton.IsEnabled = done;
        if (done)
            _timer.Stop();
    }

    // The ad's video first, where the app gave one and the host plays it, full screen as a network shows its
    // interstitial: its Close and Go Premium end the ad as this page's own buttons do. A video gone before it could be
    // closed leaves this page as the ad, with its own whole wait, as on a paired phone's browser, whose host plays none:
    // the wait that ran under the video would let the person close the ad at once
    private async Task RunVideo(CancellationToken cancellationToken)
    {
        // a page gone as the video ended acts no more
        if (await PlayVideo(cancellationToken) is not { } result || cancellationToken.IsCancellationRequested)
            return;

        if (result == AssetVideoPlayerResult.Left) {
            RestartWait();
            return;
        }

        // the video has had its time, and the page's wait with it; ending the ad fails as the page's own buttons do
        _remaining = 0;
        ShowRemaining();
        try {
            await Dismiss(learnMore: result == AssetVideoPlayerResult.Action, cancellationToken);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            // the page went as it ended the ad
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    // How the video ended, or null where there is none to play or the page went. One that failed counts as gone too
    private async Task<AssetVideoPlayerResult?> PlayVideo(CancellationToken cancellationToken)
    {
        try {
            if (VhApp.State.InternalAdVideo is not { } video || AvaloniaUiHosting.VideoPlayer is not { } player ||
                !player.CanPlay(video.AssetPath))
                return null;

            return await player.Play(new AssetVideoPlayerParams {
                AssetPath = video.AssetPath,
                BackgroundColor = System.Drawing.Color.FromArgb(video.BackgroundColor),
                CloseText = Strings.Current.Close,
                ActionText = Strings.Current.GoPremium,
                SkipOffset = VhApp.Descriptor.IsDebugMode ? TimeSpan.Zero : VideoSkipOffset
            }, cancellationToken);
        }
        catch (Exception ex) {
            if (cancellationToken.IsCancellationRequested)
                return null; // the page went, and its video with it

            VhLogger.Instance.LogWarning(ex, "The ad's video failed, so its page shows.");
            return AssetVideoPlayerResult.Left;
        }
    }

    // a whole wait from now: the timer may still run from the page's start, and its Start keeps the tick it has due
    private void RestartWait()
    {
        _remaining = AdSeconds;
        ShowRemaining();
        _timer.Stop();
        _timer.Start();
    }

    private async void OnCloseClick(object? sender, RoutedEventArgs e)
    {
        try {
            await Dismiss(learnMore: false, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async void OnLearnMoreClick(object? sender, RoutedEventArgs e)
    {
        try {
            await Dismiss(learnMore: true, CancellationToken.None);
        }
        catch (Exception ex) {
            await this.ReportError(ex, CancellationToken.None);
        }
    }

    private async Task Dismiss(bool learnMore, CancellationToken cancellationToken)
    {
        if (_remaining > 0 && !VhApp.Descriptor.IsDebugMode)
            return;

        // dismissed once the app has the answer: a request that was lost, from a paired browser say, leaves Back to close
        // the ad
        await VhApp.Api.App.InternalAdDismiss(learnMore ? ShowAdResult.Clicked : ShowAdResult.Closed,
            cancellationToken);
        _isDismissed = true;
        if (learnMore)
            _host.Replace(new PurchaseSubscriptionView(_host, null));
        else
            _host.GoHome();
    }

    // The ad is not closed here: a page replaced by the next ad's would close that ad, which is the one waiting then
    public void Dispose()
    {
        _timer.Stop();
        _lifetimeCancellationTokenSource.TryCancel();
        _lifetimeCancellationTokenSource.Dispose();
    }
}
