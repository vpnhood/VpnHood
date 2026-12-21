namespace VpnHood.Core.Client.Devices.Abstractions.UiContexts;

/// <summary>
/// Defines the app's UI as the device sees it, as an activity on Android, in which the device shows its prompts and
/// the app its ads.
/// </summary>
public interface IUiContext
{
    /// <summary>
    /// Determines whether the UI is gone, as far as the platform tells: a desktop reports a hidden window as gone, and
    /// iOS never reports one.
    /// </summary>
    /// <returns>A task whose result is <see langword="true"/> if it is; otherwise, <see langword="false"/>.</returns>
    Task<bool> IsDestroyed();

    /// <summary>
    /// Determines whether the UI is shown to the user, as far as the platform tells: Android checks its view, and iOS
    /// always answers <see langword="true"/>.
    /// </summary>
    /// <returns>A task whose result is <see langword="true"/> if it is; otherwise, <see langword="false"/>.</returns>
    Task<bool> IsActive();

    /// <summary>
    /// Waits until the UI is fully drawn: its page is on the screen for the person to use. A platform whose UI does not
    /// tell answers at once.
    /// </summary>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task that represents the asynchronous operation.</returns>
    /// <remarks>What can wait, as an ad's preload, lets the page come first, which on a slow phone it would hold up.</remarks>
    /// <exception cref="OperationCanceledException">
    /// <paramref name="cancellationToken"/> was canceled, or the UI was gone before it was drawn.
    /// </exception>
    Task WaitForFullyDrawn(CancellationToken cancellationToken) => Task.CompletedTask;
};