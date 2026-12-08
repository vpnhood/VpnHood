using Android.Webkit;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Logging;
using NativeWebView = Android.Webkit.WebView;

namespace VpnHood.AppHosting.WebView.Android;

// The report viewer's web view client. A render process that goes asks every live web view whether it recovers, and a
// web view with no client answers no, which ends the app: this one closes the viewer, which destroys the view
internal sealed class AndroidReportViewerClient(Action closeViewer) : WebViewClient
{
    public override bool OnRenderProcessGone(NativeWebView? view, RenderProcessGoneDetail? detail)
    {
        VhLogger.Instance.LogWarning("The report viewer's render process is gone; closing the viewer.");
        closeViewer();
        return true;
    }
}
