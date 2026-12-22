using System.Drawing;

namespace VpnHood.AppHosting.Avalonia;

/// <summary>
/// Represents what an <see cref="IAssetVideoPlayer"/> plays: the video, the colour around it, and the words of its
/// buttons.
/// </summary>
public sealed class AssetVideoPlayerParams
{
    /// <summary>Gets the video's path among the app package's assets, as <c>ads/internal-ad.mp4</c>.</summary>
    public required string AssetPath { get; init; }

    /// <summary>
    /// Gets the colour of the screen around the video, where its shape is not the screen's; a dark one, as the buttons
    /// over it are white.
    /// </summary>
    public required Color BackgroundColor { get; init; }

    /// <summary>Gets the Close button's words.</summary>
    public required string CloseText { get; init; }

    /// <summary>Gets the words of the button beside Close, whose action is the caller's.</summary>
    public required string ActionText { get; init; }

    /// <summary>
    /// Gets the time the video plays before the person can close it or choose the action, as VAST's <c>skipoffset</c>, or
    /// <see langword="null"/>, the default, for its whole length.
    /// </summary>
    public TimeSpan? SkipOffset { get; init; }
}
