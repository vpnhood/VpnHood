using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Api.App;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppHosting.WebView.Windows;

// A run's launches (WindowsWebViewUi), the access keys to import and the Quick Launches, one after another in the order
// they came, each to its end before the next starts, the run's own first: an import makes its key's server the chosen
// one, which a Quick Launch after it connects to. A launch's caller waits for its own; its cancel ends it, or drops it
// while it waits its turn, and the next still waits for the one before. A failure is logged, and the page shows a
// connect's, which the app keeps as the state's last error.
internal sealed class WebViewLaunches(VpnHoodApi api)
{
    private readonly Lock _lock = new();
    private Task _turn = Task.CompletedTask; // the last launch's turn, at its end whatever it ended with

    public Task ImportAccessKey(string accessKey, CancellationToken cancellationToken)
    {
        lock (_lock) {
            var launch = ImportAccessKeyAfter(_turn, accessKey, cancellationToken);
            _turn = EndOfTurn(_turn, launch);
            return launch;
        }
    }

    public Task QuickLaunch(CancellationToken cancellationToken)
    {
        lock (_lock) {
            var launch = QuickLaunchAfter(_turn, cancellationToken);
            _turn = EndOfTurn(_turn, launch);
            return launch;
        }
    }

    // Through the app, the key's server made the chosen one: the page has the words, and it shows the server as it
    // reads the configuration again. One the app refuses is in the log only, as the page has no way to be told.
    private async Task ImportAccessKeyAfter(Task turn, string accessKey, CancellationToken cancellationToken)
    {
        // off the caller's thread, which holds the launches' lock
        await turn.WaitAsync(cancellationToken)
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ForceYielding);
        cancellationToken.ThrowIfCancellationRequested();
        try {
            var profile = await api.VpnProfiles.AddByAccessKey(accessKey.Trim(), cancellationToken)
                .ConfigureAwait(false);

            var info = await api.App.GetInfo(cancellationToken).ConfigureAwait(false);
            var userSettings = info.UserSettings;
            userSettings.VpnProfileId = profile.VpnProfileId;
            await api.App.SetUserSettings(userSettings, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) {
            VhLogger.Instance.LogError(ex, "Could not import the access key the app was opened with.");
        }
    }

    // Through the app, with its chosen server, as the page's Connect does when it has nothing to ask; the page shows
    // the connect as it reads the state.
    private async Task QuickLaunchAfter(Task turn, CancellationToken cancellationToken)
    {
        // off the caller's thread, which holds the launches' lock
        await turn.WaitAsync(cancellationToken)
            .ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing | ConfigureAwaitOptions.ForceYielding);
        cancellationToken.ThrowIfCancellationRequested();
        try {
            var state = await api.App.GetState(cancellationToken).ConfigureAwait(false);
            if (state.CanConnect)
                await api.App.Connect(null, null, ConnectPlanId.Normal, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException) {
            VhLogger.Instance.LogError(ex, "Could not connect for a Quick Launch.");
        }
    }

    // a launch's turn ends with the one before it and its own, so a launch whose caller gave up early lets no later one
    // start beside the launch before it
    private static async Task EndOfTurn(Task previousTurn, Task launch)
    {
        await previousTurn.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await launch.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
    }
}
