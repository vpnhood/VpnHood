namespace VpnHood.AppHosting.Avalonia.Desktop;

// A run's hides of its window and the shows asked for since (AvaloniaDesktopHost): a window hidden while the app's VPN
// is up ends the run once the VPN is down, unless a newer hide came, or a show was asked for since the hide or is still
// on its way to the window. One lock orders the hides, the shows and the end, so a show asked for after a poll's last
// look keeps the run, and none goes to a run that is ending.
internal sealed class AvaloniaWindowHides
{
    private readonly Lock _lock = new();
    private int _hideNumber;
    private int _showCount; // the shows asked for, a hide's own count says which came after it
    private int _hideShowCount;
    private int _pendingShowCount; // asked for, and not yet shown
    private bool _isEnding;

    // before the window hides, so a show asked for from then on counts against this hide
    public int Hide()
    {
        lock (_lock) {
            _hideShowCount = _showCount;
            return ++_hideNumber;
        }
    }

    // a show on its way to the window; false where the run is ending, which shows nothing more
    public bool BeginShow()
    {
        lock (_lock) {
            if (_isEnding)
                return false;

            _showCount++;
            _pendingShowCount++;
            return true;
        }
    }

    // the show done, on the window's thread
    public void EndShow()
    {
        lock (_lock)
            _pendingShowCount--;
    }

    public bool IsHidden(int hide)
    {
        lock (_lock)
            return IsHiddenCore(hide);
    }

    // The end the hide's poll decided, once more under the lock: true where the hide still stands, and from then no
    // show goes to the window
    public bool TryEnd(int hide)
    {
        lock (_lock) {
            if (!IsHiddenCore(hide))
                return false;

            _isEnding = true;
            return true;
        }
    }

    private bool IsHiddenCore(int hide)
    {
        return hide == _hideNumber && _showCount == _hideShowCount && _pendingShowCount == 0 && !_isEnding;
    }
}
