using System.Drawing;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.Core;
using VpnHood.AppHosting.WebView.Windows.WinNative;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Graphics;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppHosting.WebView.Windows;

// A window WebView2 draws a page in, as WPF's WebView2 control did: the controller made for it
// (CreateController), kept the size of its client area, rendering only while the window shows,
// handed the window's focus, and closed with the window. What else the window's owner wants of a
// message, its own handler does.
internal sealed class WebView2Window
{
    private const uint WmDestroy = 0x0002;
    private const uint WmMove = 0x0003;
    private const uint WmSize = 0x0005;
    private const uint WmSetFocus = 0x0007;
    private const uint WmShowWindow = 0x0018;
    private const int SizeMinimized = 1;
    private readonly VhColor? _background;
    private readonly Win32Window.MessageHandler? _onMessage;
    private CoreWebView2Controller? _controller;

    // what makes a controller still being made stale: a later ask, a close, the window's end
    private int _controllerGeneration;
    private bool _isDestroyed;

    public WebView2Window(string title, uint style, IntPtr owner, VhColor? background,
        Win32Window.MessageHandler? onMessage)
    {
        _background = background;
        _onMessage = onMessage;
        Window = new Win32Window(title, style, owner, background, OnMessage);
    }

    public Win32Window Window { get; }

    // On the window's thread, whose loop WebView2 answers through. Null where the window went, or a later ask or a close
    // came, while it was made: it then closes that controller alone, and leaves the window to what came after.
    public async Task<CoreWebView2Controller?> CreateController(CoreWebView2Environment environment)
    {
        if (_isDestroyed)
            return null;

        var generation = ++_controllerGeneration;
        var controller = await TryCreateController(environment, generation);
        if (controller == null)
            return null;

        if (generation != _controllerGeneration) {
            VhInvoker.TryInvoke("close a web view's controller made too late", LogLevel.Debug, controller.Close);
            return null;
        }

        // the window's before it is set up, so one whose setup fails is still closed with the window, or by the next ask
        _controller = controller;

        // the window's colour until the page paints, not WebView2's white
        if (_background is { } color)
            controller.DefaultBackgroundColor = Color.FromArgb(255, color.R, color.G, color.B);

        // a Tab past the page's last control comes back to its first: the window has nothing else
        controller.MoveFocusRequested += (_, e) => {
            e.Handled = true;
            controller.MoveFocus(e.Reason);
        };

        controller.Bounds = ToRectangle(Window.ClientRect);
        controller.IsVisible = Window is { IsVisible: true, IsMinimized: false };

        // the focus the window got before the page was there to take it
        if (GetFocus() == Window.Handle)
            controller.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);

        return controller;
    }

    // a stale one's failure is no one's: what came after has the window
    private async Task<CoreWebView2Controller?> TryCreateController(CoreWebView2Environment environment, int generation)
    {
        try {
            return await environment.CreateCoreWebView2ControllerAsync(Window.Handle);
        }
        catch (Exception) when (generation != _controllerGeneration) {
            return null;
        }
    }

    // On the window's thread: a controller whose browser process is gone, before another is made for the window, and
    // one still being made with it. WebView2's own close, which a dead process may refuse, is logged.
    public void CloseController()
    {
        _controllerGeneration++;
        var controller = _controller;
        _controller = null;
        if (controller != null)
            VhInvoker.TryInvoke("close the web view's controller", LogLevel.Warning, controller.Close);
    }

    // A controller whose browser process has ended throws until it is made again; the owner's handler runs all the
    // same, as the main window's WM_DESTROY ends the run.
    private IntPtr? OnMessage(uint msg, IntPtr wParam, IntPtr lParam)
    {
        if (msg == WmDestroy) {
            _isDestroyed = true;
            _controllerGeneration++;
        }

        if (_controller is { } controller)
            VhInvoker.TryInvoke("pass a window message to the web view", LogLevel.Warning,
                () => OnControllerMessage(controller, msg, wParam));

        return _onMessage?.Invoke(msg, wParam, lParam);
    }

    private void OnControllerMessage(CoreWebView2Controller controller, uint msg, IntPtr wParam)
    {
        switch (msg) {
            case WmSize:
                controller.IsVisible = wParam != SizeMinimized && Window.IsVisible;
                if (wParam != SizeMinimized)
                    controller.Bounds = ToRectangle(Window.ClientRect);
                break;

            case WmShowWindow:
                controller.IsVisible = wParam != 0 && !Window.IsMinimized;
                break;

            // where the page's own popups - a list, the IME - open
            case WmMove:
                controller.NotifyParentWindowPositionChanged();
                break;

            // The keyboard is the page's, the window's whole content. Windows gives the focus to
            // the window itself on every activation, so the page's focus would show no ring and
            // take no key until a click or a Tab - on the TV UI, a remote it ignores (owner,
            // 2026-09-13).
            case WmSetFocus:
                controller.MoveFocus(CoreWebView2MoveFocusReason.Programmatic);
                break;

            case WmDestroy:
                _controller = null;
                controller.Close();
                break;
        }
    }

    private static Rectangle ToRectangle(Win32Rect clientRect)
    {
        return new Rectangle(0, 0, clientRect.Width, clientRect.Height);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetFocus();
}
