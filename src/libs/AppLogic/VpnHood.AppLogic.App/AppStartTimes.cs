namespace VpnHood.AppLogic.App;

/// <summary>
/// Represents how long the app took to open, step by step, each time counted from the opening: the person's tap, as far as
/// the platform tells.
/// </summary>
public class AppStartTimes
{
    /// <summary>
    /// Gets the time until the app's window was on the screen, with whatever it shows first, or <see langword="null"/>
    /// where the opening ended before.
    /// </summary>
    public required TimeSpan? Window { get; init; }

    /// <summary>Gets the time until the app had started behind it, and its page could be made.</summary>
    public required TimeSpan App { get; init; }

    /// <summary>
    /// Gets the time until the app's page was on the screen, or <see langword="null"/> where the opening ended before.
    /// </summary>
    public required TimeSpan? Page { get; init; }

    /// <summary>
    /// Gets the time the opening ended before the page, as the person left the app or the platform stopped it, as with the
    /// screen off, or <see langword="null"/> where the page came.
    /// </summary>
    public required TimeSpan? Left { get; init; }

    /// <summary>
    /// Gets a value indicating whether the process began for this opening, with the runtime to load, rather than for
    /// something else before it.
    /// </summary>
    public required bool IsCold { get; init; }
}
