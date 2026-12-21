namespace VpnHood.AppHosting.Avalonia.Android;

// The UI's start, one for the app's process, as its activities see it, on the main thread alone. The order is Android's:
// it calls an app frozen whose window takes no touch or key for five seconds, and a slow phone needs longer than that for
// the whole start. So an activity makes its window with Avalonia alone, and the rest of the start comes after its first
// frame.
internal interface IAndroidAvaloniaApplication
{
    // starts Avalonia, once: an activity's own create needs it
    void StartAvalonia();

    // starts the rest, the app and the UI, once, off the main thread
    void StartUi();

    // calls it once the app has started and the UI has its look, so that an activity can make its page: in a message of
    // its own, so that Android can bring a touch before it
    void WhenUiReady(Action action);

    // takes the opening's steps that an activity sees; from StartAvalonia on
    AndroidStartReporter StartReporter { get; }
}
