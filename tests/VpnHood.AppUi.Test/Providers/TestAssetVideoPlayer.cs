using VpnHood.AppHosting.Avalonia;

namespace VpnHood.AppUi.Test.Providers;

// A host's video player as a test sees it: it shows nothing, and each video it holds ends as the test says, at once or
// when the test ends it
internal sealed class TestAssetVideoPlayer : IAssetVideoPlayer
{
    private readonly Task<AssetVideoPlayerResult> _end;
    private readonly bool _isVideoHeld;

    public TestAssetVideoPlayer(AssetVideoPlayerResult result, bool isVideoHeld = true)
        : this(Task.FromResult(result), isVideoHeld)
    {
    }

    public TestAssetVideoPlayer(Task<AssetVideoPlayerResult> end, bool isVideoHeld = true)
    {
        _end = end;
        _isVideoHeld = isVideoHeld;
    }

    public AssetVideoPlayerParams? LastParams { get; private set; }

    public bool CanPlay(string assetPath) => _isVideoHeld;

    public Task<AssetVideoPlayerResult> Play(AssetVideoPlayerParams videoParams, CancellationToken cancellationToken)
    {
        LastParams = videoParams;
        return _end.WaitAsync(cancellationToken);
    }
}
