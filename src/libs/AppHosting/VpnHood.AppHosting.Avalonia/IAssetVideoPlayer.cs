namespace VpnHood.AppHosting.Avalonia;

/// <summary>
/// Defines a player of a video that ships in the app's package, full screen over the UI, as an ad network shows its
/// interstitial: from the video's skip offset, or its end, the person chooses Close or the action beside it.
/// </summary>
/// <remarks>A host gives one where its platform plays such a video (<see cref="AvaloniaUiHosting.VideoPlayer"/>).</remarks>
public interface IAssetVideoPlayer
{
    /// <summary>Gets a value indicating whether the app's package holds a video as the player plays it.</summary>
    /// <param name="assetPath">The video's path among the package's assets, as <c>ads/internal-ad.mp4</c>.</param>
    /// <returns><see langword="true"/> where the player can play it; otherwise, <see langword="false"/>.</returns>
    bool CanPlay(string assetPath);

    /// <summary>
    /// Plays a video full screen until the person's choice, which it takes from the video's skip offset, or its end. An app
    /// that is not in front plays none: its screen would open over another app, or not at all.
    /// </summary>
    /// <remarks>
    /// It needs the app's window, and fails without it, as the app's <c>UiContextNotAvailableException</c>.
    /// </remarks>
    /// <param name="videoParams">The video, the colour around it, and the words of its buttons.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests; a cancel closes the video.</param>
    /// <returns>
    /// A task whose result is how the video ended; <see cref="AssetVideoPlayerResult.Left"/> also where it never opened, as
    /// where the app was not in front.
    /// </returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    /// <exception cref="InvalidOperationException">The video could not be opened or played.</exception>
    Task<AssetVideoPlayerResult> Play(AssetVideoPlayerParams videoParams, CancellationToken cancellationToken);
}
