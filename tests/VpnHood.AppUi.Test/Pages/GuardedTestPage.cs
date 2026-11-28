using Avalonia.Controls;
using VpnHood.AppUi.Avalonia.Classic.Views;

namespace VpnHood.AppUi.Test.Pages;

// A page whose leave waits for the test's answer, as a page's own question to the person waits for theirs.
public sealed class GuardedTestPage : UserControl, IPage, ILeaveGuard
{
    private readonly TaskCompletionSource<bool> _answer = new();

    public int AskCount { get; private set; }

    public void Answer(bool canLeave)
    {
        _answer.TrySetResult(canLeave);
    }

    public Task<bool> CanLeave(CancellationToken cancellationToken)
    {
        AskCount++;
        return _answer.Task;
    }

    public void FocusDefault()
    {
    }
}
