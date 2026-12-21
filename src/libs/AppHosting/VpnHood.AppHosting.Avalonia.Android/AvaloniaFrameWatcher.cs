using Android.Graphics;
using Android.Views;
using Avalonia;
using Avalonia.Android;
using Avalonia.Rendering.Composition;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppHosting.Avalonia.Android;

// Tells when Avalonia's first frame is in the window. Its view draws on a surface of its own, which Android makes after the
// view has entered the window, and which shows as a black hole in it until Avalonia has drawn there.
internal sealed class AvaloniaFrameWatcher : Java.Lang.Object, ISurfaceHolderCallback
{
    private readonly Visual _page;
    private readonly Action _frameShown;
    private int _surfaceId; // the surface of the moment, or none after one has gone, as with the screen off

    private AvaloniaFrameWatcher(Visual page, Action frameShown)
    {
        _page = page;
        _frameShown = frameShown;
    }

    // page: what Avalonia's view shows. frameShown: called once, on the main thread; never where the view has gone before
    // it drew, as its activity has then
    public static void Watch(AvaloniaView view, Visual page, Action frameShown)
    {
        var holder = (view.GetChildAt(0) as SurfaceView)?.Holder ??
                     throw new InvalidOperationException("Avalonia's view has no surface.");

        holder.AddCallback(new AvaloniaFrameWatcher(page, frameShown));
    }

    // after Avalonia's own callback, at which it starts to draw
    public void SurfaceCreated(ISurfaceHolder holder)
    {
        _ = NotifyWhenRendered(holder, ++_surfaceId);
    }

    public void SurfaceChanged(ISurfaceHolder holder, Format format, int width, int height)
    {
    }

    public void SurfaceDestroyed(ISurfaceHolder holder)
    {
        _surfaceId++;
    }

    // a wait that fails still tells, as the page is there all the same
    private async Task NotifyWhenRendered(ISurfaceHolder holder, int surfaceId)
    {
        // back on the main thread, as the view is Android's
        await VhInvoker.TryInvokeAsync("wait for the page's first frame", LogLevel.Warning, () => {
            var compositor = ElementComposition.GetElementVisual(_page)?.Compositor ??
                             throw new InvalidOperationException("The page is not in Avalonia's view.");

            return compositor.RequestCompositionBatchCommitAsync().Rendered;
        }).ConfigureAwait(true);

        // a frame of a surface that has gone since is not in the window
        if (surfaceId != _surfaceId)
            return;

        holder.RemoveCallback(this);
        _frameShown();
    }
}
