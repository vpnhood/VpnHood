using Android.Content;
using Android.Graphics;
using Android.Views;
using VpnHood.Net.Toolkit.Utils;
using Microsoft.Extensions.Logging;

namespace VpnHood.AppHosting.Avalonia.Android;

// What the activity shows until its page has drawn: the launch screen Android showed before it, its colour and the app's
// icon as Android 12 and later draw it there. Plain Android views, as Avalonia has no page yet. Nothing in it moves: on two
// slow cores a progress line took half of the processor from the start it stood for. It takes the touches, which are not
// for the page that is being made under it.
internal sealed class AndroidStartView : FrameLayout
{
    private const int IconSize = 160; // dp, as Android 12 draws an icon with a ground of its own

    public AndroidStartView(Context context) : base(context)
    {
        Clickable = true;
        Background = GetWindowBackground(context);

        // the app's own icon, as the launcher shows it; a package with none shows the colour alone
        var icon = VhInvoker.TryInvoke("read the app's icon for its start", LogLevel.Debug,
            () => context.PackageManager?.GetApplicationIcon(context.ApplicationInfo ??
                throw new InvalidOperationException("The app has no application info.")));

        var iconView = new ImageView(context) { ImportantForAccessibility = ImportantForAccessibility.No };
        iconView.SetImageDrawable(icon);
        iconView.ClipToOutline = true;
        iconView.OutlineProvider = new CircleOutline();
        var iconSize = (int)(IconSize * (Resources?.DisplayMetrics?.Density ?? 1));
        AddView(iconView, new LayoutParams(iconSize, iconSize, GravityFlags.Center));
    }

    // the theme's, which is the launch screen's
    private static global::Android.Graphics.Drawables.Drawable? GetWindowBackground(Context context)
    {
        using var attributes = context.ObtainStyledAttributes([global::Android.Resource.Attribute.WindowBackground]);
        var background = attributes.GetDrawable(0);
        attributes.Recycle();
        return background;
    }

    private sealed class CircleOutline : ViewOutlineProvider
    {
        public override void GetOutline(View? view, Outline? outline)
        {
            if (view != null)
                outline?.SetOval(0, 0, view.Width, view.Height);
        }
    }
}
