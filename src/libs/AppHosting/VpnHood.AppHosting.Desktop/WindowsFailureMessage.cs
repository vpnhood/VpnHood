using System.Runtime.InteropServices;

namespace VpnHood.AppHosting.Desktop;

// Windows' own message box, the last way to tell a person why the app could not run (DesktopUiWindow.RunMessage): it
// loads nothing of the UI, so it shows where the UI's own message failed too, as after a UI start that failed half way.
// On another system it shows nothing, and the log has the failure.
internal static class WindowsFailureMessage
{
    private const uint MbOk = 0x0000;
    private const uint MbIconError = 0x0010;
    private const uint MbSetForeground = 0x00010000;

    // on the calling thread, until the person closes it
    public static void Show(string appName, string text)
    {
        if (OperatingSystem.IsWindows())
            MessageBoxW(IntPtr.Zero, text, appName, MbOk | MbIconError | MbSetForeground);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int MessageBoxW(IntPtr hWnd, string text, string caption, uint type);
}
