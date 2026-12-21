using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using VpnHood.AppHosting.Desktop.Abstractions;
using VpnHood.Net.Toolkit.Graphics;

namespace VpnHood.AppHosting.Avalonia;

/// <summary>Represents the Avalonia application a VpnHood UI derives from: one view, whatever hosts it.</summary>
/// <remarks>
/// A single-view host, as Android, tvOS or a browser, gets it as the main view; a desktop host gets it in a window that
/// cannot be resized or maximized, in the shape the UI states (<see cref="WindowFit"/>), fitted to its screen. The host
/// gives the UI the app's API, and configures it, before its look is loaded and its view is made; the views read nothing
/// else. That is before Avalonia starts, but on Android, whose host starts Avalonia first, then loads the look and makes
/// a view for each activity by itself.
/// </remarks>
public abstract class VpnHoodAvaloniaAppBase : Application
{
    /// <summary>Creates the UI's main view, once the head has configured the UI.</summary>
    /// <returns>The view.</returns>
    protected abstract Control CreateMainView();

    /// <summary>
    /// Gets the colour of the system's chrome around the UI, as a desktop window's title bar or Android's system bars: the
    /// window background its theme names; or <see langword="null"/> where the UI's content names none, and the host chooses
    /// the chrome's colour.
    /// </summary>
    public VhColor? ChromeColor => AvaloniaUiHosting.ThemeColors.WindowBackgroundColor;

    /// <summary>Gets the shape a desktop window takes for this UI: its layout's, which only its design knows.</summary>
    public abstract DesktopWindowFitOptions WindowFit { get; }

    /// <summary>
    /// Gets a value indicating whether the UI draws its TV layout: on a TV, and not as the remote a paired phone shows.
    /// </summary>
    /// <remarks>
    /// It can change while the app runs, as on a desktop switched into TV mode, where the UI then makes its view again; a
    /// host reads it as the view is made and as it fits the window, and never keeps it.
    /// </remarks>
    public abstract bool IsTvUi { get; }

    /// <summary>
    /// Gets the words a desktop host shows around the UI, in the UI's language: its tray's, its taskbar button's, and its
    /// message's where it has no app to give the UI.
    /// </summary>
    public abstract IDesktopStrings DesktopStrings { get; }

    /// <summary>
    /// Imports an access key the system opened the app with, as the chosen server, and says so, or that it could not read
    /// the key, in the UI's own words.
    /// </summary>
    /// <param name="accessKey">The access key, as a desktop launch read it from its file.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    /// <remarks>It is called on the UI thread, once the view is made.</remarks>
    public abstract Task ImportAccessKey(string accessKey, CancellationToken cancellationToken);

    /// <summary>
    /// Imports an access key's file the system opened the app with, as iOS hands it over, as <see cref="ImportAccessKey"/>
    /// does.
    /// </summary>
    /// <param name="file">The file.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    /// <remarks>It is called on the UI thread, once the view is made.</remarks>
    public abstract Task ImportAccessKeyFile(IStorageFile file, CancellationToken cancellationToken);

    /// <summary>
    /// Connects as the UI's Connect button does, for a Quick Launch, as the Windows Store edition's own entry in Start,
    /// unless the app is connected or on its way.
    /// </summary>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    /// <remarks>It is called on the UI thread, once the view is made.</remarks>
    public abstract Task QuickLaunch(CancellationToken cancellationToken);

    /// <summary>Loads the UI's look: its palettes, its fonts and its styles. The default loads none.</summary>
    /// <remarks>
    /// It is called once, on the UI thread, before the UI's first view, with the app's API given to the UI; a window with
    /// no app to show, and Avalonia's designer, have it called with none.
    /// </remarks>
    protected internal virtual void LoadLook()
    {
    }

    // Android's: its host starts Avalonia before the app, whose options name the look and whose API the views read, so it
    // does the rest itself once the app has started (LoadLook, CreateConfiguredMainView)
    private bool IsHostedByActivities => ApplicationLifetime is IActivityApplicationLifetime;

    /// <inheritdoc/>
    /// <remarks>It loads the UI's look, but on Android, where the app has not started yet.</remarks>
    public sealed override void Initialize()
    {
        if (!IsHostedByActivities)
            LoadLook();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It gives the host's lifetime the UI's view, as that lifetime takes one; Android's, and Avalonia's designer, which
    /// makes the UI with no app, get none.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The UI has the app's API but has not been configured, and the host's lifetime takes its view at once, as a desktop's
    /// or a single view's does.
    /// </exception>
    public override void OnFrameworkInitializationCompleted()
    {
        // Avalonia's designer makes the UI with no app and gives it no API: it gets no view
        if (AvaloniaUiHosting.IsInit && !IsHostedByActivities)
            ShowMainView();
        base.OnFrameworkInitializationCompleted();
    }

    private void ShowMainView()
    {
        switch (ApplicationLifetime) {
            case IClassicDesktopStyleApplicationLifetime desktop:
                desktop.MainWindow = new Window {
                    Title = AvaloniaUiHosting.AppName,
                    CanResize = false,
                    CanMaximize = false,
                    Background = ThemeBrush("BackgroundBrush"),
                    Content = CreateConfiguredMainView()
                };
                break;

            case ISingleViewApplicationLifetime singleView:
                singleView.MainView = CreateConfiguredMainView();
                break;
        }
    }

    /// <summary>
    /// Makes a new view in the desktop window, for what the views read only as they are made; a view in any other host
    /// stays as it is.
    /// </summary>
    /// <exception cref="InvalidOperationException">The head has not configured the UI.</exception>
    public void ReloadMainView()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime { MainWindow: { } window })
            window.Content = CreateConfiguredMainView();
    }

    // The view, once the head has prepared the UI: the folder it draws from, and the app configured
    // for it (AvaloniaUiHosting.StartAsync).
    internal Control CreateConfiguredMainView()
    {
        if (!AvaloniaUiHosting.IsConfigured)
            throw new InvalidOperationException(
                $"The UI has not been configured. A head must call {nameof(AvaloniaUiHosting)}.{nameof(AvaloniaUiHosting.StartAsync)} before the view is made.");

        var view = CreateMainView();
        return IsTvUi ? new TvScreenFit { Child = view } : view;
    }

    // the theme's brush for the one surface XAML does not reach: the desktop window itself. A UI
    // that names no such brush gets the platform's own window background.
    private IBrush? ThemeBrush(string key)
    {
        return this.TryFindResource(key, out var value) ? value as IBrush : null;
    }
}
