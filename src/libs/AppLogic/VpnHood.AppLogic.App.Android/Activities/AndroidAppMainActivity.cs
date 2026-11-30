using VpnHood.Core.Client.Devices.Android.ActivityEvents;

namespace VpnHood.AppLogic.App.Android.Activities;

/// <summary>
/// Represents a head's main activity that leaves its work to the app's main activity handler, which it makes as it is
/// created (<see cref="CreateMainActivityHandler"/>).
/// </summary>
public abstract class AndroidAppMainActivity : ActivityEvent
{
    /// <summary>Gets the activity's handler, once it is made, or <see langword="null"/>.</summary>
    private AndroidAppMainActivityHandler? MainActivityHandler { get; set; }

    /// <summary>Creates the handler that does the activity's work for the app.</summary>
    /// <returns>The handler.</returns>
    protected abstract AndroidAppMainActivityHandler CreateMainActivityHandler();

    /// <inheritdoc/>
    /// <remarks>It makes the handler before the base raises the create event, so the handler sees it.</remarks>
    protected override void OnCreate(Bundle? savedInstanceState)
    {
        // must before base.OnCreate to make sure event is fired
        MainActivityHandler = CreateMainActivityHandler();
        base.OnCreate(savedInstanceState);
    }
}
