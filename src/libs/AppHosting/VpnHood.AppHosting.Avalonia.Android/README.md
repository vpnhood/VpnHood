# The Avalonia UI on Android

The Application and the activity that host `VpnHood.AppHosting.Avalonia` on Android. The
activity shows its window at once and the UI's page as soon as the app has started, which the
Application does once for the process, behind that window; the activity also speaks the app's
activity-event contract, so the app can ask for VPN permission and take access-key intents. A
head's Application and launcher activity ARE these two: they derive from
`AndroidAvaloniaApplication<TUi>` and `AndroidAvaloniaMainActivity<TUi>` and get these pages.

The theme comes with this package (`Resources/values/themes.xml`, `Theme.VpnHood.Avalonia`) and a
head names it. Its parent is `Theme.AppCompat.NoActionBar` for one reason: Avalonia's own
`AvaloniaActivity` derives from `AppCompatActivity`, which refuses to start under a theme from any
other family. Nothing of AppCompat is asked for beyond that parent, and a head that wants a
cold-start background sets it there: Android's launch screen wears this theme, and so does the
activity's start view after it (`AndroidStartView`), which adds the app's icon as Android 12 draws
it on its launch screen.

A head declares two things:

```csharp
// one for the process: the activity has it start the app, all in the base class
[Application(...)]
public class App(IntPtr javaReference, JniHandleOwnership transfer)
    : AndroidAvaloniaApplication<ClassicAvaloniaApp>(javaReference, transfer)
{
    // asked for only in the app's own process, never in the VPN service's or the tile's
    protected override AppInitParams CreateInitParams() => new() { ... };
}

// the launcher, and this UI's activity: one class, wearing this package's theme
[Activity(MainLauncher = true, Theme = "@style/Theme.VpnHood.Avalonia", ...)]
public class MainActivity : AndroidAvaloniaMainActivity<ClassicAvaloniaApp>
{
    // the head's access keys, when it takes any
    protected override AndroidMainActivityOptions CreateActivityOptions() => new() { ... };
}
```

The UI never touches the app itself: it reads and acts through the app's API (`VhApp`, the six
controller interfaces of the web server), which in process is the controllers called directly -
no listener, no JSON - and in a paired browser is the same API over HTTP.

## The start

Android calls an app frozen whose window takes no touch or key for five seconds, and a slow phone
needs longer than that for the whole start. So the order is the window, the app, the page:

1. `Application.OnCreate` sets the process up and starts nothing. Android runs it in the VPN
   service's and the quick tile's processes too, and in the app's own for a library's job with
   nobody looking.
2. The first activity starts Avalonia, without the UI's look, as the app's options name it, and
   lays its start overlay over its window (`AndroidStartOverlay`, showing `AndroidStartView`): the
   launch screen's own look, in plain Android views. Behind it the app and the UI's content - its
   words, its fonts - start on the pool (`AndroidAppStartup`), once per process.
3. Back on the main thread, the UI's look is loaded (`VpnHoodAvaloniaAppBase.LoadLook`). Then each
   activity whose window has drawn gives its Avalonia root the look's theme, which the root, made
   before the look, has missed; makes its page (`CreateMainView`), hands itself to the app as its UI
   context, and puts the page under the overlay. Menus and a text box's Paste open in that theme's
   layers, so a look needs one for `EmbeddableControlRoot`, as Avalonia's Fluent and Simple themes have.
4. The overlay goes once the page has drawn (`AvaloniaFrameWatcher`), and the activity is fully
   drawn: what can wait, as an ad's preload, starts then (`IUiContext.WaitForFullyDrawn`).

An activity made later in the same process, as on a return to the app, goes the same way and finds
the app started. The start's work is `AndroidAppStartup`'s, once per process, and the cover's is
`AndroidStartOverlay`'s, one activity's. The application keeps what Android calls it for; the
activity keeps the order of the steps above, the keys it holds while the cover is up, and what
reaches it before the app has it: the intents, a link's key kept across Android ending the
process, and a resume.
