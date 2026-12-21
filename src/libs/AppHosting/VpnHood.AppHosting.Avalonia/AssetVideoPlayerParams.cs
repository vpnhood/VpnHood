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
    /// Gets a value indicating whether the person may close the video before its end, as a debug build's way past the
    /// wait. The default is <see langword="false"/>.
    /// </summary>
    public bool CanCloseEarly { get; init; }
}
