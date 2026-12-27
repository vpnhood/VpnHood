using VpnHood.AppLogic.Api;
using VpnHood.AppHosting.Common;
using VpnHood.AppHosting.Desktop.Abstractions;
using VpnHood.Net.Toolkit.Assets;

namespace VpnHood.AppHosting.Avalonia;

// A host that starts the app in its process before Avalonia waits for it on the thread that called, deliberately, rather
// than on a worker. Blocking a thread that has a synchronization context is safe here because everything it waits for
// configures away from it (TaskExtensions.Vhc) - the rule this repo's async code already follows, and the one to keep
// when adding to this path.

/// <summary>
/// Provides the Avalonia UI's start, for every host: the app's API handed to the UI, then the UI's content, its words
/// and its fonts, and the app configured for the UI.
/// </summary>
/// <remarks>
/// A desktop window, an iOS scene and a browser page run it before Avalonia starts, as the app's options name the UI's
/// look. Android, whose window must show before the app has started, runs it after, off the main thread, and has the UI
/// load its look then. The host's lifetime and its UI context stay the host's.
/// </remarks>
public static class AvaloniaUiHosting
{
    private static string? _appName;

    /// <summary>
    /// Starts the UI: hands it the app's API, prepares its content and its theme's colours, then has it configure the app
    /// for it.
    /// </summary>
    /// <typeparam name="TUi">The UI's application.</typeparam>
    /// <param name="api">The app's API: the app's own in process, or the same six interfaces over HTTP from a browser page.</param>
    /// <param name="uiAssetProvider">The UI's content store, which the UI reads its pictures and its words from.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled, or, over HTTP, a request timed out.
    /// </exception>
    /// <exception cref="System.Net.Http.HttpRequestException">Over HTTP, the app could not be reached.</exception>
    /// <exception cref="VpnHood.Net.Toolkit.ApiClients.ApiException">
    /// Over HTTP, the app failed with an exception of a type the transport does not rebuild, or answered with an error it
    /// does not name.
    /// </exception>
    /// <exception cref="InvalidOperationException"><paramref name="uiAssetProvider"/> is <see langword="null"/>.</exception>
    public static async Task StartAsync<TUi>(VpnHoodApi api, IAssetProvider? uiAssetProvider,
        CancellationToken cancellationToken)
        where TUi : IAvaloniaUi
    {
        var assets = uiAssetProvider ?? throw new InvalidOperationException(
            "The head has named no AppOptions.UiZipAssets, and this UI reads its pictures and its words from them.");

        await TUi.InitAsync(api, cancellationToken).ConfigureAwait(false);

        // the host's own read, of only what stays as it is while the app runs: the TV layout, which does not, is the
        // UI's to say
        var info = await api.App.GetInfo(cancellationToken).ConfigureAwait(false);
        _appName = info.Descriptor.AppName;

        await TUi.PrepareContentAsync(assets, cancellationToken).ConfigureAwait(false);
        ThemeColors = await ThemeColors.LoadAsync(assets, info.Descriptor.UiTheme, cancellationToken).ConfigureAwait(false);
        await TUi.ConfigureAsync(cancellationToken).ConfigureAwait(false);
        IsConfigured = true;
    }

    /// <summary>Gets the app's name, as the app's information gave it when the UI was started.</summary>
    /// <exception cref="InvalidOperationException">The UI has not been started (<see cref="StartAsync{TUi}"/>).</exception>
    public static string AppName => _appName ?? throw new InvalidOperationException(
        $"The UI has not been started. A head must call {nameof(AvaloniaUiHosting)}.{nameof(StartAsync)} first.");

    // Avalonia's designer makes the UI with no app: no view is made then.
    internal static bool IsInit => _appName != null;

    // The view is made only once the UI's content is in place and the app is configured for it.
    internal static bool IsConfigured { get; private set; }

    // The colours of the OS chrome around the UI, its theme's (ThemeColors), as StartAsync read them
    // from the UI's store; the system's until then.
    internal static ThemeColors ThemeColors { get; private set; } = new();

    /// <summary>
    /// Gets or sets the system's ways for links and the clipboard where Avalonia's own are refused, as in a sandboxed app,
    /// which a desktop host names before the UI starts; or <see langword="null"/> for Avalonia's own.
    /// </summary>
    public static IDesktopShell? Shell { get; set; }

    /// <summary>
    /// Gets or sets how a text file, by its name and its text, is handed to the person through a browser page's downloads,
    /// so it lands on the device in their hand; the browser host names it, and it is <see langword="null"/> anywhere else.
    /// </summary>
    public static Action<string, string>? DownloadText { get; set; }

    /// <summary>
    /// Gets or sets how a browser page on plain http puts text on the clipboard, where the browser gives Avalonia's own way
    /// none; the browser host names it, and it is <see langword="null"/> anywhere else.
    /// </summary>
    public static Action<string>? CopyText { get; set; }

    /// <summary>
    /// Gets or sets how a browser page loads itself again, as when the sign-in it ran under has ended; the browser host
    /// names it, and it is <see langword="null"/> anywhere else.
    /// </summary>
    public static Action? ReloadPage { get; set; }

    /// <summary>
    /// Gets or sets how a browser page leaves for another page, in its own tab, which leads back to a new page of the UI, as a
    /// sign-in's does; the browser host names it, and it is <see langword="null"/> anywhere else.
    /// </summary>
    public static Action<Uri>? LeavePage { get; set; }

    /// <summary>
    /// Gets or sets the address by which the page that the UI had left for (<see cref="LeavePage"/>) led the browser back, until
    /// the UI goes on from there; the browser host names it, and it is <see langword="null"/> for a page opened in any other way.
    /// </summary>
    public static Uri? ReturnedUrl { get; set; }

    /// <summary>
    /// Gets or sets whether the system has a proxy that its apps take while the VPN is on, rather than the VPN, which the
    /// UI tells the person of in a session; a desktop host names it where the system keeps such a proxy (Windows), and
    /// it is <see langword="null"/> anywhere else.
    /// </summary>
    /// <remarks>The UI asks it at each refresh of its state while connected, on the UI thread, so it must be quick.</remarks>
    public static Func<bool>? HasSystemProxy { get; set; }

    /// <summary>
    /// Gets or sets the player of a video of the app's package, full screen over the UI, which the UI's own ad plays before
    /// its page where the app gives one; a host names it where its platform plays such a video (Android), and it is
    /// <see langword="null"/> anywhere else.
    /// </summary>
    public static IAssetVideoPlayer? VideoPlayer { get; set; }
}
