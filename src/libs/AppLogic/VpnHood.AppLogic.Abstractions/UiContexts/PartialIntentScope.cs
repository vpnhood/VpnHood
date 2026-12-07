namespace VpnHood.AppLogic.Abstractions.UiContexts;

// A partial intent's mark while its scope lives, ended once however often the scope is disposed: a second dispose took
// the shared count below another scope's, which then read as none running while it ran, and as one running for good
// after it ended
internal class PartialIntentScope : IDisposable
{
    private static int _partialIntentCounter;
    private int _isDisposed;

    public static bool IsRunning => Volatile.Read(ref _partialIntentCounter) != 0;

    public PartialIntentScope()
    {
        Interlocked.Increment(ref _partialIntentCounter);
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _isDisposed, 1) == 0)
            Interlocked.Decrement(ref _partialIntentCounter);
    }
}
