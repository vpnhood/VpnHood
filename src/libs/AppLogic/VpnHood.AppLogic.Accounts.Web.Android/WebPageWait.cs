namespace VpnHood.AppLogic.Accounts.Web.Android;

/// <summary>The one sign-in that waits for its page (<see cref="WebPageActivity"/>).</summary>
/// <param name="isAnswer">Whether an address that opened the app is the page's answer.</param>
internal sealed class WebPageWait(Func<Uri, bool> isAnswer)
{
    private readonly TaskCompletionSource<Uri> _answer = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Task<Uri> Answer => _answer.Task;

    public bool IsAnswer(Uri uri)
    {
        return isAnswer(uri);
    }

    public void SetAnswer(Uri answer)
    {
        _answer.TrySetResult(answer);
    }

    public void SetException(Exception exception)
    {
        _answer.TrySetException(exception);
    }

    public void Cancel(CancellationToken cancellationToken)
    {
        _answer.TrySetCanceled(cancellationToken);
    }
}
