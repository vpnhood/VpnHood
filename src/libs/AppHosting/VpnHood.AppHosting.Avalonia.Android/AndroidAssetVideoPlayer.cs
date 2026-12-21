using VpnHood.AppLogic.Abstractions.UiContexts;
using VpnHood.AppLogic.App.Android.Activities;
using VpnHood.Core.Client.Devices.Android;
using VpnHood.Core.Common.Exceptions;

namespace VpnHood.AppHosting.Avalonia.Android;

// The UI's video player on Android: AssetVideoActivity over the app's activity of the moment
internal sealed class AndroidAssetVideoPlayer : IAssetVideoPlayer
{
    // a stored, not deflated, entry, as AssetVideoActivity reads the video where it lies: a missing or deflated one opens
    // no descriptor
    public bool CanPlay(string assetPath)
    {
        try {
            // closed here, as the wrapper's Dispose lets go of the Java object and not of its file
            using var descriptor = global::Android.App.Application.Context.Assets?.OpenFd(assetPath);
            descriptor?.Close();
            return descriptor != null;
        }
        catch (Java.IO.IOException) {
            return false;
        }
    }

    public async Task<AssetVideoPlayerResult> Play(AssetVideoPlayerParams videoParams,
        CancellationToken cancellationToken)
    {
        // a window that is gone plays nothing: the page shows, as where the video fails
        var uiContext = (AndroidUiContext)AppUiContext.RequiredContext;
        if (uiContext.Activity.IsDestroyed)
            throw new UiContextNotAvailableException();

        // nor one in the background: Android 10 and later refuse to start the video's screen from there, and 9 and
        // before open it over whatever the person is using; the page is the ad then, with its own wait
        if (!await uiContext.IsActive().ConfigureAwait(false))
            return AssetVideoPlayerResult.Left;

        var result = await AssetVideoActivity.PlayAsync(uiContext.ActivityEvent, new AssetVideoParams {
            AssetPath = videoParams.AssetPath,
            BackgroundColor = videoParams.BackgroundColor,
            CloseText = videoParams.CloseText,
            ActionText = videoParams.ActionText,
            CanCloseEarly = videoParams.CanCloseEarly
        }, cancellationToken).ConfigureAwait(false);

        return result switch {
            AssetVideoResult.Closed => AssetVideoPlayerResult.Closed,
            AssetVideoResult.Action => AssetVideoPlayerResult.Action,
            _ => AssetVideoPlayerResult.Left
        };
    }
}
