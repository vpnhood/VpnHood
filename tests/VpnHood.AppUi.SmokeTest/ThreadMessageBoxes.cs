using System.Runtime.InteropServices;
using System.Text;

namespace VpnHood.AppUi.SmokeTest;

// The message boxes a thread shows, found and read from another thread, as a person sees them.
internal static class ThreadMessageBoxes
{
    private const string DialogClassName = "#32770";
    private const int MessageTextId = 0xFFFF;
    private const uint WmClose = 0x0010;

    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

    public static uint CurrentThreadId => GetCurrentThreadId();

    // the box showing the text, once one does
    public static async Task<IntPtr> WaitFor(uint threadId, string text, TimeSpan timeout,
        CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline) {
            if (Find(threadId, text) is var box && box != IntPtr.Zero)
                return box;

            await Task.Delay(TimeSpan.FromMilliseconds(50), cancellationToken);
        }

        throw new AssertFailedException($"No message box showed \"{text}\".");
    }

    public static IntPtr Find(uint threadId, string text)
    {
        var found = IntPtr.Zero;
        EnumThreadWindows(threadId, (hWnd, _) => {
            if (IsDialog(hWnd) && ReadText(hWnd) == text)
                found = hWnd;
            return found == IntPtr.Zero;
        }, IntPtr.Zero);

        return found;
    }

    public static void Close(IntPtr box)
    {
        PostMessageW(box, WmClose, IntPtr.Zero, IntPtr.Zero);
    }

    // every box the thread shows, as a failed test's
    public static void CloseAll(uint threadId)
    {
        EnumThreadWindows(threadId, (hWnd, _) => {
            if (IsDialog(hWnd))
                Close(hWnd);
            return true;
        }, IntPtr.Zero);
    }

    private static bool IsDialog(IntPtr hWnd)
    {
        var className = new StringBuilder(16);
        GetClassNameW(hWnd, className, className.Capacity);
        return className.ToString() == DialogClassName;
    }

    private static string ReadText(IntPtr box)
    {
        var text = new StringBuilder(1024);
        GetWindowTextW(GetDlgItem(box, MessageTextId), text, text.Capacity);
        return text.ToString();
    }

    [DllImport("user32.dll")]
    private static extern bool EnumThreadWindows(uint threadId, EnumWindowsProc callback, IntPtr lParam);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetClassNameW(IntPtr hWnd, StringBuilder className, int maxCount);

    [DllImport("user32.dll")]
    private static extern IntPtr GetDlgItem(IntPtr hDlg, int id);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetWindowTextW(IntPtr hWnd, StringBuilder text, int maxCount);

    [DllImport("user32.dll")]
    private static extern bool PostMessageW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam);

    [DllImport("kernel32.dll")]
    private static extern uint GetCurrentThreadId();
}
