using Avalonia;
using Avalonia.Controls;
using Avalonia.Markup.Xaml;
using Avalonia.Platform.Storage;
using VpnHood.AppLogic.Api;
using VpnHood.AppUi.Common;
using VpnHood.AppHosting.Avalonia;
using VpnHood.AppHosting.Desktop.Abstractions;
using VpnHood.AppUi.Avalonia.Classic.Helpers;
using VpnHood.AppUi.Avalonia.Classic.Resources;
using VpnHood.AppUi.Avalonia.Classic.Styles;
using VpnHood.AppUi.Avalonia.Classic.ViewModels;
using VpnHood.AppUi.Avalonia.Classic.Views;
using VpnHood.Net.Toolkit.Assets;
using VpnHood.Net.Toolkit.Graphics;

namespace VpnHood.AppUi.Avalonia.Classic;

// VpnHood's own Avalonia UI: every page, in one responsive layout. A head
// names this class as its UI (AvaloniaDesktopHost.Run<ClassicAvaloniaApp>, the Android
// application's type argument, the iOS delegate's) and gets these pages, these controls and these
// two palettes; a head that names another gets that one instead, and none of this is in its build.
public class ClassicAvaloniaApp : VpnHoodAvaloniaAppBase, IAvaloniaUi
{
    // The views made and not gone, the last made or shown last at the end, whose snackbar an imported key's message
    // goes on: one per run, but one per activity on Android, where the activity in front hands over its key as it is
    // made. A view joins as it is made, as a launch a tray-started desktop app takes before its window first shows - a
    // key's import, a Quick Launch - goes to it, and leaves as it leaves its window, as its activity's destroy takes
    // it, and the one before it is the last again
    private readonly List<MainView> _mainViews = [];

    // The words this UI has, which it declares to the app as the host configures it (ConfigureAsync).
    public static IReadOnlyList<string> AvailableCultures => Strings.AvailableCultures;

    // The window on a desktop: a phone's shape where its screen has room for it; else landscape, as
    // wide as the home needs to show its rows whole in every language (Client's "no server selected"
    // in Spanish and Portuguese is the longest), which also puts them beside the circle, as it does
    // over 600, and never lower than the home with the countdown, which takes about 380 (the plain
    // one breaks at 340).
    public override DesktopWindowFitOptions WindowFit { get; } = new() {
        PhoneSize = new VhSize(400, 700),
        LandscapeWidth = 800,
        MinLandscapeHeight = 400
    };

    public override bool IsTvUi => VhApp.IsTvUi;

    // the words the desktop host shows around this UI: the tray's, the taskbar button's, its message's
    public override IDesktopStrings DesktopStrings { get; } = new ClassicDesktopStrings();

    // The app the pages read: before Avalonia starts, as its features decide the theme.
    public static Task InitAsync(VpnHoodApi api, CancellationToken cancellationToken)
    {
        return VhApp.Init(api, cancellationToken);
    }

    // What this UI needs before its first view, out of the store the head hands in: the words, and
    // the fonts. The head calls it, so the moment is the head's - on Android before the activity's
    // view, from a browser page once the API is up - and the fonts are registered as soon as
    // Avalonia can take them (AppAssets.PrepareAsync).
    public static async Task PrepareContentAsync(IAssetProvider assets, CancellationToken cancellationToken)
    {
        await Strings.InitAsync(assets, cancellationToken).ConfigureAwait(false);
        await AppAssets.PrepareAsync(assets, cancellationToken).ConfigureAwait(false);
    }

    // The app told which languages this UI has words for, and given its words for the app's own text,
    // again on every change of language: once the words are loaded (PrepareContentAsync).
    public static Task ConfigureAsync(CancellationToken cancellationToken)
    {
        return VhApp.Configure(AvailableCultures, cancellationToken);
    }

    public override void Initialize()
    {
        // The fonts of the store, before the styles that name them are read with the XAML below -
        // where the head has prepared the content by now (a desktop host, iOS, a browser).
        // Android's Application starts Avalonia before its activity prepares the content - and in
        // processes that never get one - so there the preparing registers them itself, before the
        // activity's view.
        if (AppAssets.IsPrepared)
            AppAssets.RegisterFonts();

        // The palettes first, both of them, and only then the XAML: the styles it loads name their
        // keys with StaticResource, which is read as they load and never again - so a palette that
        // arrives afterwards paints nothing. Blue is the default; the look's own palette is merged
        // over it, where the head hands the UI the app's API first (Avalonia's designer, given none,
        // keeps the default), and a dictionary merged later wins.
        Resources.MergedDictionaries.Add(new BlueTheme());
        var themeOverride = AppTheme.OverrideFor(VhApp.IsInit ? VhApp.Descriptor.UiTheme : null);
        if (themeOverride != null)
            Resources.MergedDictionaries.Add(themeOverride);

        AvaloniaXamlLoader.Load(this);

        // a screen reader hears a button by the words it shows, not by its content's type
        AutomationNames.Register();

        // TODO Accessibility waits on Avalonia (12.2.0), with nothing worked around here. On Android,
        // TalkBack stops on every part of a button (AvaloniaUI/Avalonia #22616); making a button's parts
        // Raw only moves their words into the button's own speech. Android and iOS have no live texts
        // (LiveText). No platform's text size or reduce-motion setting is read, and the paired phone's
        // browser page shows a screen reader nothing. Once Avalonia has these, walk the app again with
        // TalkBack and with VoiceOver, which was never walked.
    }

    protected override Control CreateMainView()
    {
        var mainView = new MainView();
        mainView.AttachedToVisualTree += (_, _) => MoveToLast(mainView);
        mainView.DetachedFromVisualTree += (_, _) => _mainViews.Remove(mainView);
        _mainViews.Add(mainView);
        return mainView;
    }

    private void MoveToLast(MainView mainView)
    {
        _mainViews.Remove(mainView);
        _mainViews.Add(mainView);
    }

    public override Task ImportAccessKey(string accessKey, CancellationToken cancellationToken)
    {
        return MainViewModel.ImportAccessKey(accessKey, cancellationToken);
    }

    public override Task ImportAccessKeyFile(IStorageFile file, CancellationToken cancellationToken)
    {
        return MainViewModel.ImportAccessKeyFile(file, cancellationToken);
    }

    public override Task QuickLaunch(CancellationToken cancellationToken)
    {
        return MainViewModel.QuickLaunch(cancellationToken);
    }

    private MainViewModel MainViewModel => _mainViews.LastOrDefault()?.ViewModel ??
                                           throw new InvalidOperationException("The UI has no view yet.");
}
