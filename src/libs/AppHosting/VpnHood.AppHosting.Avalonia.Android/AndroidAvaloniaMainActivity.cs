using Android.Content;
using Android.Content.PM;
using Android.Content.Res;
using Android.Runtime;
using Android.Views;
using Avalonia.Android;
// this file sits in a namespace called Avalonia, so the framework type needs an explicit name
using AvaloniaApplication = Avalonia.Application;
using VpnHood.AppLogic.App.Android.Activities;
using VpnHood.Core.Client.Devices.Android.ActivityEvents;
using VpnHood.Core.Client.Devices.Android.Utils;
using VpnHood.AppLogic.Abstractions.UiContexts;
using VpnHood.Net.Toolkit.Graphics;

namespace VpnHood.AppHosting.Avalonia.Android;

/// <summary>
/// Represents the Avalonia UI's main activity on Android: Avalonia's main activity, raising the app's activity events
/// itself and leaving the rest to the app's main activity handler.
/// </summary>
/// <remarks>
/// It first shows the launch screen's own look, and its page once its window has drawn and the app has started, which the
/// first activity of a process has started behind it. Till then it answers Back, and a touch or a key does nothing.
/// <para>
/// The handler gives the app the UI context it needs to ask for VPN permission, and takes the access-key intents and the
/// activity results. The Back key, a remote's or a phone's, reaches Avalonia, which the UI answers. On a phone the
/// activity requests portrait, as the UI's wide layout is for tablets, TVs and windows; it asks at run time, not in the
/// manifest, whose portrait would make Google Play hide the app from TVs.
/// </para>
/// </remarks>
/// <typeparam name="TUi">The UI's application.</typeparam>
public class AndroidAvaloniaMainActivity<TUi> : AvaloniaMainActivity, IActivityEvent
    where TUi : VpnHoodAvaloniaAppBase, IAvaloniaUi
{
    // in the saved state: whether the launch's own intent has reached the app, for an activity made again from it
    private const string LaunchTakenKey = "VpnHood.LaunchTaken";

    private AndroidAppMainActivityHandler? MainActivityHandler { get; set; } // comes with the page
    private AndroidStartView? _startView; // over the page until the page has drawn
    private Bundle? _savedInstanceState; // for the handler
    private readonly List<Intent?> _newIntents = []; // those that came before there was a handler to take them
    private bool _isResumed;
    private readonly TaskCompletionSource _fullyDrawn = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <inheritdoc/>
    public event EventHandler<ActivityResultEventArgs>? ActivityResultEvent;
    /// <inheritdoc/>
    public event EventHandler<CreateEventArgs>? CreateEvent;
    /// <inheritdoc/>
    public event EventHandler<NewIntentEventArgs>? NewIntentEvent;
    /// <inheritdoc/>
    public event EventHandler<RequestPermissionsResultArgs>? RequestPermissionsResultEvent;
    /// <inheritdoc/>
    public event EventHandler<KeyDownArgs>? KeyDownEvent;
    /// <inheritdoc/>
    public event EventHandler<Configuration>? ConfigurationChangedEvent;
    /// <inheritdoc/>
    public event EventHandler? PauseEvent;
    /// <inheritdoc/>
    public event EventHandler? ResumeEvent;
    /// <inheritdoc/>
    public event EventHandler? DestroyEvent;
    /// <inheritdoc/>
    public Activity Activity => this;
    /// <inheritdoc/>
    public Task FullyDrawn => _fullyDrawn.Task;

    /// <summary>
    /// Creates the activity's options: the access-key schemes and file types a head takes. The default takes none.
    /// </summary>
    /// <returns>The options.</returns>
    protected virtual AndroidMainActivityOptions CreateActivityOptions()
    {
        return new AndroidMainActivityOptions();
    }

    private IAndroidAvaloniaApplication App => Application as IAndroidAvaloniaApplication ??
                                               throw new InvalidOperationException(
                                                   "The app's application does not derive from AndroidAvaloniaApplication.");

    /// <inheritdoc/>
    /// <remarks>
    /// It requests portrait on a phone, and shows its start view. Once its window has drawn and the app has started, it
    /// makes the UI's page and raises <see cref="CreateEvent"/>, at which the app takes the activity as its UI context.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The app's application does not derive from <see cref="AndroidAvaloniaApplication{TUi}"/>.
    /// </exception>
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        _savedInstanceState = savedInstanceState;
        App.StartAvalonia();
        ApplyOrientation();
        base.OnCreate(savedInstanceState); // with no page yet

        // before the window's first layout: Avalonia keeps the insets it read then
        AndroidAppMainActivityHandler.ConfigureStartWindow(this);

        // on the window itself, over the content, which Avalonia sets anew as the page comes
        var decorView = Window?.DecorView as ViewGroup ?? throw new InvalidOperationException("The activity has no window.");
        _startView = new AndroidStartView(this);
        decorView.AddView(_startView, new ViewGroup.LayoutParams(ViewGroup.LayoutParams.MatchParent,
            ViewGroup.LayoutParams.MatchParent));

        // Android 12's launch screen goes at once, as the start view looks the same: by itself it fades the icon away first
        if (OperatingSystem.IsAndroidVersionAtLeast(31))
            SplashScreen.SetOnExitAnimationListener(new LaunchScreenRemover());

        // the rest once the window has drawn, and so takes touches and keys: a post to a view waits for that
        decorView.Post(() => {
            App.StartReporter.WindowShown();
            App.StartUi();
            App.WhenUiReady(ShowPage);
        });
    }

    // The page, under the start view until it has drawn. It is made first, as it takes the access key of the launch, and
    // shown last, as from then on it asks the app for this window: its bars' height, and the account's sign-in
    private void ShowPage()
    {
        if (IsDestroyed || IsFinishing)
            return;

        var ui = AvaloniaApplication.Current as VpnHoodAvaloniaAppBase ??
                 throw new InvalidOperationException("The Avalonia UI is not the app's.");

        var page = ui.CreateConfiguredMainView();
        HandToApp(ui.ChromeColor);
        Content = page;

        // the view Avalonia has just set
        var avaloniaView = FindViewById<ViewGroup>(global::Android.Resource.Id.Content)?.GetChildAt(0) as AvaloniaView ??
                           throw new InvalidOperationException("The activity does not show Avalonia's view.");

        AvaloniaFrameWatcher.Watch(avaloniaView, page, RemoveStartView);
    }

    private void RemoveStartView()
    {
        (_startView?.Parent as ViewGroup)?.RemoveView(_startView);
        _startView = null;

        // once the window has drawn without it, which a post waits for as it did for the first frame
        Window?.DecorView.Post(() => {
            if (!_fullyDrawn.TrySetResult())
                return; // the activity went before

            App.StartReporter.PageShown();
            ReportFullyDrawn(); // Android's own measure of the start
        });
    }

    // The app gets this activity here, never before its window is built. Whoever has it may read its window on a thread
    // of its own, as the ads SDK does, and the first read of a window builds it: beside base.OnCreate, which builds it
    // too, that crashed the start. Then what came while there was nobody to take it
    private void HandToApp(VhColor? chromeColor)
    {
        // the system bars take the UI's chrome colour, which its theme's manifest gave as the UI was started
        MainActivityHandler = new AndroidAvaloniaMainActivityHandler(this, CreateActivityOptions(), Task.FromResult(chromeColor));
        CreateEvent?.Invoke(this, new CreateEventArgs { SavedInstanceState = _savedInstanceState });

        // An activity made again before the one it replaces handed its launch over, as after Android ended the process in
        // the background: the launch's intent, a link's key, is still to be taken. State saved without the word, by an older
        // version, counts as taken, so nothing is taken twice
        if (_savedInstanceState?.GetBoolean(LaunchTakenKey, true) == false)
            _newIntents.Insert(0, Intent);

        foreach (var intent in _newIntents)
            NewIntentEvent?.Invoke(this, new NewIntentEventArgs { Intent = intent });

        _newIntents.Clear();
        if (_isResumed)
            TellResumed();
    }

    private void TellResumed()
    {
        ResumeEvent?.Invoke(this, EventArgs.Empty);
        AppUiContext.NotifyResumed();
    }

    // A phone stays upright: the UI's wide layout is for tablets, TVs and windows, not a phone on its
    // side. Asked at run time, never in the manifest, whose portrait would make Play hide the app from
    // TVs. Asked again on every configuration change, so a fold opened into a tablet turns.
    private void ApplyOrientation()
    {
        RequestedOrientation = AndroidUtils.IsPhone(this)
            ? ScreenOrientation.Portrait
            : ScreenOrientation.Unspecified;
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It keeps whether the launch's own intent has reached the app: an activity made again from this state before it had,
    /// as after Android ended the process in the background, hands it over then.
    /// </remarks>
    protected override void OnSaveInstanceState(Bundle outState)
    {
        base.OnSaveInstanceState(outState);
        outState.PutBoolean(LaunchTakenKey, MainActivityHandler != null);
    }

    /// <inheritdoc/>
    /// <remarks>It raises <see cref="NewIntentEvent"/>, once the activity has its page.</remarks>
    protected override void OnNewIntent(Intent? intent)
    {
        base.OnNewIntent(intent);
        if (MainActivityHandler == null)
            _newIntents.Add(intent);
        else
            NewIntentEvent?.Invoke(this, new NewIntentEventArgs { Intent = intent });
    }

    /// <inheritdoc/>
    /// <remarks>It raises <see cref="RequestPermissionsResultEvent"/>.</remarks>
    public override void OnRequestPermissionsResult(int requestCode, string[] permissions,
        [GeneratedEnum] Permission[] grantResults)
    {
        RequestPermissionsResultEvent?.Invoke(this, new RequestPermissionsResultArgs {
            RequestCode = requestCode,
            Permissions = permissions,
            GrantResults = grantResults
        });
        base.OnRequestPermissionsResult(requestCode, permissions, grantResults);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// While the start view is up, only the system's own keys pass, as Back and the volume: the page that is made under it
    /// has the focus already, and is not the person's to press yet.
    /// </remarks>
    public override bool DispatchKeyEvent(KeyEvent? e)
    {
        return _startView != null && e is { IsSystem: false } || base.DispatchKeyEvent(e);
    }

    /// <inheritdoc/>
    /// <remarks>It raises <see cref="KeyDownEvent"/> first; a key a handler handles does not reach the base.</remarks>
    public override bool OnKeyDown([GeneratedEnum] Keycode keyCode, KeyEvent? e)
    {
        var args = new KeyDownArgs { KeyCode = keyCode, KeyEvent = e };
        KeyDownEvent?.Invoke(this, args);
        return args.IsHandled || base.OnKeyDown(keyCode, e);
    }

    /// <inheritdoc/>
    /// <remarks>It raises <see cref="ActivityResultEvent"/>.</remarks>
    protected override void OnActivityResult(int requestCode, [GeneratedEnum] Result resultCode, Intent? data)
    {
        ActivityResultEvent?.Invoke(this, new ActivityResultEventArgs {
            RequestCode = requestCode,
            ResultCode = resultCode,
            Data = data
        });
        base.OnActivityResult(requestCode, resultCode, data);
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It raises <see cref="ResumeEvent"/>, and tells the app's UI context the app is in front again, once the activity has
    /// its page.
    /// </remarks>
    protected override void OnResume()
    {
        base.OnResume();
        _isResumed = true;
        if (MainActivityHandler != null)
            TellResumed();
    }

    /// <inheritdoc/>
    /// <remarks>It raises <see cref="PauseEvent"/>.</remarks>
    protected override void OnPause()
    {
        _isResumed = false;
        PauseEvent?.Invoke(this, EventArgs.Empty);
        base.OnPause();
    }

    /// <inheritdoc/>
    /// <remarks>It has the app start also where the window has not drawn, as with the screen off.</remarks>
    protected override void OnStop()
    {
        base.OnStop();
        if (_fullyDrawn.Task.IsCompleted)
            return;

        App.StartReporter.PersonLeft();
        App.StartUi();
    }

    /// <inheritdoc/>
    /// <remarks>It raises <see cref="DestroyEvent"/>, and lets the app's main activity handler go.</remarks>
    protected override void OnDestroy()
    {
        _fullyDrawn.TrySetCanceled();
        DestroyEvent?.Invoke(this, EventArgs.Empty);
        MainActivityHandler = null;
        base.OnDestroy();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It requests portrait again on a phone, and releases the request on a larger screen, as a fold opened into a tablet;
    /// then it raises <see cref="ConfigurationChangedEvent"/>.
    /// </remarks>
    public override void OnConfigurationChanged(Configuration newConfig)
    {
        base.OnConfigurationChanged(newConfig);
        ApplyOrientation();
        ConfigurationChangedEvent?.Invoke(this, newConfig);
    }
}
