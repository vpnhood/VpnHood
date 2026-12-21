namespace VpnHood.AppLogic.Api.Ads;

/// <summary>
/// Represents the video of the UI's own ad, which a UI whose host plays one shows full screen before the ad's page
/// (<see cref="App.AppState.InternalAdVideo"/>).
/// </summary>
public class InternalAdVideo
{
    /// <summary>Gets the video's path among the app package's assets, as <c>ads/internal-ad.mp4</c>.</summary>
    public required string AssetPath { get; init; }

    /// <summary>
    /// Gets the colour of the screen around the video, where its shape is not the screen's, as ARGB
    /// (<see cref="System.Drawing.Color.ToArgb"/>).
    /// </summary>
    public required int BackgroundColor { get; init; }
}
