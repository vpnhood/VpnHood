namespace VpnHood.AppHosting.Avalonia;

/// <summary>Specifies how a video an <see cref="IAssetVideoPlayer"/> played ended.</summary>
public enum AssetVideoPlayerResult
{
    /// <summary>
    /// The video's screen ended before the person chose, as where the system finished it, or never opened, as where the
    /// app was not in front.
    /// </summary>
    Left,

    /// <summary>The person closed it, or left it, once it could be closed (<see cref="AssetVideoPlayerParams.SkipOffset"/>).</summary>
    Closed,

    /// <summary>The person chose the action, once the video could be closed.</summary>
    Action
}
