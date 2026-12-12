namespace VpnHood.AppLogic.App.Android.Activities;

// The plays under way, each under an id no other play has, in this process or another, which its screen carries in its
// intent. A screen ends its play only while it holds it: a late word of an ended play, a screen of one canceled before
// it came, one Android brings back after the process ended, and one whose play a screen made again took over find
// nothing. Each play ends once. No Android type here: the tests build it too.
internal sealed class AssetVideoPlays<TScreen, TResult> where TScreen : class
{
    private readonly Lock _lock = new();
    private readonly Dictionary<Guid, TaskCompletionSource<TResult>> _results = [];
    private readonly Dictionary<Guid, TScreen> _screens = [];

    // A play, which its screen ends through the result given
    public Guid Begin(TaskCompletionSource<TResult> result)
    {
        lock (_lock) {
            var playId = Guid.NewGuid();
            _results.Add(playId, result);
            return playId;
        }
    }

    // A screen made for its play, the first or one made again; false where the play has ended, so the screen closes
    public bool Attach(Guid playId, TScreen screen)
    {
        lock (_lock) {
            if (!_results.ContainsKey(playId))
                return false;

            _screens[playId] = screen;
            return true;
        }
    }

    // A screen Android destroys without its finish, for a change it does not handle or while the person is away: the
    // one made again takes the play over
    public void Detach(Guid playId, TScreen screen)
    {
        lock (_lock) {
            if (IsHeldBy(playId, screen))
                _screens.Remove(playId);
        }
    }

    public bool Complete(Guid playId, TScreen screen, TResult result)
    {
        return End(playId, screen)?.TrySetResult(result) == true;
    }

    public bool Fail(Guid playId, TScreen screen, Exception exception)
    {
        return End(playId, screen)?.TrySetException(exception) == true;
    }

    // A play its caller gave up, as at a cancel or a start that failed: its screen, where one is up, is the caller's
    // to close
    public TScreen? Abandon(Guid playId)
    {
        lock (_lock) {
            _results.Remove(playId);
            return _screens.Remove(playId, out var screen) ? screen : null;
        }
    }

    // the play's end, which only the screen holding it gives
    private TaskCompletionSource<TResult>? End(Guid playId, TScreen screen)
    {
        lock (_lock) {
            if (!IsHeldBy(playId, screen))
                return null;

            _screens.Remove(playId);
            return _results.Remove(playId, out var result) ? result : null;
        }
    }

    // under the lock
    private bool IsHeldBy(Guid playId, TScreen screen)
    {
        return _screens.TryGetValue(playId, out var holder) && ReferenceEquals(holder, screen);
    }
}
