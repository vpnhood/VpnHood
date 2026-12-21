using VpnHood.AppHosting.Avalonia;

namespace VpnHood.AppUi.Test.Providers;

// A host's video player as a test sees it: it shows nothing, and each video it holds ends at once as the test says
internal sealed class TestAssetVideoPlayer(AssetVideoPlayerResult result, bool isVideoHeld = true) : IAssetVideoPlayer
{
    public AssetVideoPlayerParams? LastParams { get; private set; }

    public bool CanPlay(string assetPath) => isVideoHeld;

    public Task<AssetVideoPlayerResult> Play(AssetVideoPlayerParams videoParams, CancellationToken cancellationToken)
    {
        LastParams = videoParams;
        return Task.FromResult(result);
    }
}
