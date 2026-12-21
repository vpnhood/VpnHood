using System.Drawing;
using VpnHood.AppLogic.Abstractions.Ads;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.App.Services.Ads;

/// <summary>
/// Provides the app's own interstitial, which the UI shows and ends: the ad waits until the UI dismisses it
/// (<see cref="Dismiss"/>) or fails it (<see cref="SetException"/>).
/// </summary>
/// <remarks>
/// The UI shows its page, or first, where the ad has a video (<see cref="VideoAssetPath"/>) and the UI's host plays one,
/// the video full screen, whose Close and Go Premium then end the ad as the page's own do.
/// </remarks>
public class InternalInAdProvider : IAdProvider
{
    /// <summary>
    /// Gets the path of a video among the app package's assets, as <c>ads/internal-ad.mp4</c>, which a UI whose host plays
    /// one shows full screen before the ad's page, or <see langword="null"/> for the page alone. The default is
    /// <see langword="null"/>.
    /// </summary>
    /// <remarks>
    /// The page shows instead where the host plays no video, as a paired phone's browser, or the package does not hold it
    /// as the host's player reads it, as Android's stored, not deflated, entry.
    /// </remarks>
    public string? VideoAssetPath { get; init; }

    /// <summary>
    /// Gets the colour of the screen around the video, where its shape is not the screen's: the video's own background, so
    /// a video made for another shape still fills the screen; a dark one, as the buttons over it are white. The default is
    /// black.
    /// </summary>
    public Color VideoBackgroundColor { get; init; } = Color.Black;

    /// <inheritdoc/>
    public DateTime? AdLoadedTime { get; private set; }

    /// <inheritdoc/>
    /// <value>Five minutes.</value>
    public TimeSpan AdLifeSpan => TimeSpan.FromMinutes(5);

    /// <inheritdoc/>
    /// <value><c>InternalAd</c>.</value>
    public string NetworkName => "InternalAd";

    /// <inheritdoc/>
    /// <value><see cref="AdType.InterstitialAd"/>.</value>
    public AdType AdType => AdType.InterstitialAd;

    /// <inheritdoc/>
    /// <value><see langword="true"/>.</value>
    public bool IsInternal => true;

    /// <summary>Gets a value indicating whether an ad is showing and waits for the UI to end it.</summary>
    public bool IsWaitingForAd => _showAdTask?.Task.IsCompleted is false;

    private readonly CancellationTokenSource _disposeCts = new();
    private TaskCompletionSource<ShowAdResult>? _showAdTask;

    /// <inheritdoc/>
    /// <remarks>It loads nothing and takes no cancel: it notes the time and returns at once.</remarks>
    public Task LoadAd(IUiContext uiContext, CancellationToken cancellationToken)
    {
        AdLoadedTime = FastDateTime.UtcNow;
        return Task.CompletedTask;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// The ad starts once the app's window is in front (<see cref="IUiContext.IsActive"/>): where the person has left, it
    /// waits for them to come back. The task ends with the UI's answer (<see cref="Dismiss"/>), with the exception the UI
    /// gives (<see cref="SetException"/>), or canceled, when <paramref name="cancellationToken"/> is canceled or the
    /// provider is disposed.
    /// </remarks>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled, or the provider was disposed.
    /// </exception>
    /// <exception cref="Exception">The UI failed the ad with this exception (<see cref="SetException"/>).</exception>
    public async Task<ShowAdResult> ShowAd(IUiContext uiContext, string? customData,
        CancellationToken cancellationToken)
    {
        using var showCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);

        // begun while the person is away, its page would count its time down behind another app, and its video would not
        // play
        await AppAdUtils.WaitForActiveUi(showCts.Token).Vhc();

        // a cancel ends the ad itself, not only the wait for it: the page goes, as the ad no longer waits; a newer ad
        // ends one still waiting, which no page could end any more
        var showAdTask = new TaskCompletionSource<ShowAdResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Interlocked.Exchange(ref _showAdTask, showAdTask)?.TrySetCanceled();
        await using var cancelRegistration = showCts.Token.Register(() => showAdTask.TrySetCanceled(showCts.Token));
        return await showAdTask.Task.Vhc();
    }

    /// <summary>Fails the ad showing, if one is.</summary>
    /// <param name="ex">The exception the ad's task ends with.</param>
    public void SetException(Exception ex)
    {
        _showAdTask?.TrySetException(ex);
    }

    /// <summary>Ends the ad showing, if one is.</summary>
    /// <param name="result">How the person ended it.</param>
    public void Dismiss(ShowAdResult result)
    {
        _showAdTask?.TrySetResult(result);
    }

    /// <inheritdoc/>
    /// <remarks>An ad showing, or waiting for the app's window, is canceled.</remarks>
    public void Dispose()
    {
        _disposeCts.TryCancel();
        _disposeCts.Dispose();
    }
}