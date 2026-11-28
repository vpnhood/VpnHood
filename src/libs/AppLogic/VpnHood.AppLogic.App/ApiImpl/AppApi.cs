using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.Exceptions;
using VpnHood.AppLogic.App.VpnProfiles;
using VpnHood.AppLogic.Api.Ads;
using VpnHood.AppLogic.Api.Device;
using VpnHood.AppLogic.Api.Sessions;
using VpnHood.AppLogic.Api.Settings;
using VpnHood.AppLogic.Api.SplitTunneling;
using VpnHood.AppLogic.Api.Updaters;
using VpnHood.AppLogic.App.DtoConverters;
using VpnHood.AppLogic.App.Services.Updaters;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Exceptions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.AppLogic.App.WebHosting;
using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Abstractions.UiContexts;

namespace VpnHood.AppLogic.App.ApiImpl;

// The host is asked for, not held: this exists before any listener does - in process there may
// never be one - and only the three remote-access calls, the pairing page's, need it. The one they
// need is the remote host, never the local one: a head that draws its own UI never opens a local
// listener and still pairs.
internal sealed class AppApi(VpnHoodApp app) : IAppApi
{
    // The three remote-access calls one at a time: a poll that had read the host as up bound it again after a stop
    // that came meanwhile, as the pairing screen's own close, and the listener stayed with nobody to stop it.
    private readonly AsyncLock _remoteAccessLock = new();

    private IAppWebHost RemoteWebHost => app.RemoteWebHost ??
        throw new NotSupportedException("Remote access needs a web host, and this app was given none.");

    public async Task<AppInfo> Configure(ConfigParams configParams, CancellationToken cancellationToken)
    {
        app.AppServices.CultureProvider.AvailableCultures = configParams.AvailableCultures;

        // the UI's words for the app's own text; a key it did not send keeps the resx's
        if (configParams.Strings?.Count > 0)
            app.Resources.StringProvider = new DictionaryStringProvider(configParams.Strings);

        app.UpdateUi();
        return await GetInfo(cancellationToken).Vhc();
    }

    public Task<AppInfo> GetInfo(CancellationToken cancellationToken)
    {
        return ApiTask.Run(() => new AppInfo {
            Descriptor = app.Descriptor,
            IntentFeatures = app.AppServices.DeviceUiProvider.ToIntentFeatures(app.AppServices.UserReviewProvider),
            UserSettings = JsonUtils.JsonClone(app.UserSettings), // a copy, as over HTTP: the app's own changed unsaved
            VpnProfileInfos = app.VpnProfileService.List().Select(x => x.ToInfo(app.Descriptor)).ToArray(),
            State = app.GetState(AppUiContext.Context),
            AvailableCultureInfos = app.AppServices.CultureProvider.AvailableCultures
                .Select(x => new UiCultureInfo(x))
                .ToArray()
        });
    }

    public Task<SplitIpsViaApp> GetSplitIpsViaApp(CancellationToken cancellationToken)
    {
        return ApiTask.Run(() => app.SettingsService.SplitIpViaAppSettings.Get());
    }

    public Task SetSplitIpsViaApp(SplitIpsViaApp value, CancellationToken cancellationToken)
    {
        return ApiTask.Run(() => app.SettingsService.SplitIpViaAppSettings.Set(value));
    }

    public Task<SplitIpsViaDevice> GetSplitIpsViaDevice(CancellationToken cancellationToken)
    {
        return ApiTask.Run(() => app.SettingsService.SplitIpViaDeviceSettings.Get());
    }

    public Task SetSplitIpsViaDevice(SplitIpsViaDevice value, CancellationToken cancellationToken)
    {
        return ApiTask.Run(() => app.SettingsService.SplitIpViaDeviceSettings.Set(value));
    }

    public Task<SplitDomains> GetSplitDomains(CancellationToken cancellationToken)
    {
        return ApiTask.Run(() => app.SettingsService.SplitDomainSettings.Get());
    }

    public Task SetSplitDomains(SplitDomains value, CancellationToken cancellationToken)
    {
        return ApiTask.Run(() => app.SettingsService.SplitDomainSettings.Set(value));
    }

    public Task<AppState> GetState(CancellationToken cancellationToken)
    {
        return ApiTask.Run(() => app.GetState(AppUiContext.Context));
    }

    public Task Connect(Guid? vpnProfileId,
        string? serverLocation, ConnectPlanId planId, CancellationToken cancellationToken)
    {
        return app.Connect(AppUiContext.Context,
            new ConnectOptions {
                VpnProfileId = vpnProfileId,
                ServerLocation = serverLocation,
                PlanId = planId
            }, cancellationToken);
    }

    public Task Diagnose(Guid? vpnProfileId, string? serverLocation,
        ConnectPlanId planId, CancellationToken cancellationToken)
    {
        return app.Connect(AppUiContext.Context,
            new ConnectOptions {
                VpnProfileId = vpnProfileId,
                ServerLocation = serverLocation,
                PlanId = planId,
                Diagnose = true
            }, cancellationToken);
    }

    public Task Disconnect(CancellationToken cancellationToken)
    {
        return app.Disconnect();
    }

    // each call awaits, so an app without an updater fails in the task, as the calls' other failures come
    private AppUpdaterService UpdaterService =>
        app.AppServices.UpdaterService ?? throw new NotSupportedException("App Updater is not supported.");

    public async Task<VersionCheckResult> VersionCheck(CancellationToken cancellationToken)
    {
        return await UpdaterService.CheckForUpdate(AppUiContext.Context, true, cancellationToken).Vhc();
    }

    public async Task VersionCheckPostpone(CancellationToken cancellationToken)
    {
        await UpdaterService.Postpone(cancellationToken).Vhc();
    }

    public async Task StartUpdate(CancellationToken cancellationToken)
    {
        await UpdaterService.StartUpdate(AppUiContext.Context, cancellationToken).Vhc();
    }

    public async Task CompleteUpdate(CancellationToken cancellationToken)
    {
        await UpdaterService.CompleteUpdate(AppUiContext.Context, cancellationToken).Vhc();
    }

    public async Task<bool> GetAutomaticUpdate(CancellationToken cancellationToken)
    {
        return await UpdaterService.IsAutomaticUpdateOn(cancellationToken).Vhc();
    }

    public async Task SetAutomaticUpdate(bool value, CancellationToken cancellationToken)
    {
        await UpdaterService.SetAutomaticUpdate(value, cancellationToken).Vhc();
    }

    public Task ClearLastError(CancellationToken cancellationToken)
    {
        return ApiTask.Run(app.ClearLastError);
    }

    public Task ClearReconnectRequired(CancellationToken cancellationToken)
    {
        return ApiTask.Run(app.ClearReconnectRequired);
    }

    public async Task ExtendByRewardedAd(CancellationToken cancellationToken)
    {
        await app.AdManager.ExtendByRewardedAd(AppUiContext.Context, cancellationToken).Vhc();
    }

    public async Task ShowAdPrivacyOptions(CancellationToken cancellationToken)
    {
        await app.AdManager.ShowAdPrivacyOptions(AppUiContext.Context, cancellationToken).Vhc();
    }

    public Task SetUserSettings(UserSettings userSettings, CancellationToken cancellationToken)
    {
        return ApiTask.Run(() => {
            // a copy, as over HTTP: the caller's object, kept, changed the app's settings unsaved after the call
            var settings = JsonUtils.JsonClone(userSettings);

            // The country is the server's word, never a UI's: a UI's copy older than the server's report wrote its
            // null over it, and the app lost the region at the next start.
            settings.CountryCode = app.UserSettings.CountryCode;
            app.SettingsService.Settings.UserSettings = settings;
            app.SettingsService.Save();
        });
    }

    public async Task<string> Log(CancellationToken cancellationToken)
    {
        await using var ms = new MemoryStream();
        await app.CopyLogToStream(ms).Vhc();
        ms.Seek(0, SeekOrigin.Begin);
        using var reader = new StreamReader(ms);
        return await reader.ReadToEndAsync(cancellationToken).Vhc();
    }

    public async Task<byte[]> PromotionImage(CancellationToken cancellationToken)
    {
        if (app.SettingsService.PromotionImageFilePath is null ||
            !File.Exists(app.SettingsService.PromotionImageFilePath))
            throw new NotExistsException();

        return await File.ReadAllBytesAsync(app.SettingsService.PromotionImageFilePath, cancellationToken).Vhc();
    }

    public async Task<IReadOnlyList<DeviceAppInfo>> GetInstalledApps(CancellationToken cancellationToken)
    {
        var installedApps = await app.GetInstalledApps(cancellationToken).Vhc();
        return installedApps.Select(x => x.ToAppDto()).ToArray();
    }

    public Task SetUserReview(AppUserReview userReview, CancellationToken cancellationToken)
    {
        return ApiTask.Run(() => app.SetUserReview(userReview.Rating, userReview.ReviewText));
    }

    public Task InternalAdDismiss(ShowAdResult result, CancellationToken cancellationToken)
    {
        return ApiTask.Run(() => app.AdManager.AdService.InternalAdDismiss(result.ToProvider()));
    }

    public Task InternalAdError(string errorMessage, CancellationToken cancellationToken)
    {
        return ApiTask.Run(() => app.AdManager.AdService.InternalAdError(new Exception(errorMessage)));
    }

    public Task<IReadOnlyList<string>> GetSupportedSplitCountries(CancellationToken cancellationToken)
    {
        return app.AppServices.SplitCountryService.GetSupportedSplitCountries(cancellationToken);
    }

    // The pairing screen's poll: the network can change under an open screen, so this re-reads the
    // addresses and rebinds when they moved, besides answering with the presence list. It opens
    // nothing that was closed - the screen goes on polling for a moment after an unpair, and starting
    // there would hand the phone back the line it had just cut.
    public async Task<RemoteAccessState> GetRemoteAccess(CancellationToken cancellationToken)
    {
        var host = RemoteWebHost;
        using var scope = await _remoteAccessLock.LockAsync(cancellationToken).Vhc();
        if (host.IsActive) {
            try {
                await host.EnsureStarted(cancellationToken).Vhc();
            }
            catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested) {
                // The host as it is, where the bind took nothing, as on a LAN that went: the poll's failure kept the
                // screen on the old address, which nothing answered. The host binds by itself once it can.
                VhLogger.Instance.LogDebug(ex, "The remote access's poll could not bind it again.");
            }
        }

        return BuildRemoteAccessState(host);
    }

    public async Task<RemoteAccessState> StartRemoteAccess(CancellationToken cancellationToken)
    {
        var host = RemoteWebHost;
        using var scope = await _remoteAccessLock.LockAsync(cancellationToken).Vhc();

        // A phone reaches the app only once the person allows it, as Android 17's Nearby devices: asked as the screen
        // opens. A refusal starts it all the same, and the screen says what is missing; the system lets the phone in
        // as soon as the person allows it, with the address the screen already shows.
        await RequestLocalNetwork(cancellationToken).Vhc();
        try {
            await host.EnsureStarted(cancellationToken).Vhc();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw; // a canceled start asks for nothing, so it keeps no screen on
        }
        catch {
            // A start that failed stands until a stop: the host binds once it can, under a screen that must stay on,
            // as the TV slept under the person on the phone.
            await KeepScreenOn(host, true).Vhc();
            throw;
        }

        await KeepScreenOn(host, true).Vhc();
        return BuildRemoteAccessState(host);
    }

    public async Task StopRemoteAccess(CancellationToken cancellationToken)
    {
        var host = RemoteWebHost;
        using var scope = await _remoteAccessLock.LockAsync(cancellationToken).Vhc();
        await host.Stop(cancellationToken).Vhc();
        await KeepScreenOn(host, false).Vhc();
    }

    // Not where nobody can answer it - no window, as for a start over the API - nor where it was answered already.
    // Where the system no longer asks, the page's own Allow opens the settings: the screen does not as it opens.
    private async Task RequestLocalNetwork(CancellationToken cancellationToken)
    {
        var deviceUiProvider = app.AppServices.DeviceUiProvider;
        if (deviceUiProvider.IsLocalNetworkAllowed || !deviceUiProvider.IsRequestLocalNetworkSupported ||
            AppUiContext.Context is not { } uiContext || !await uiContext.IsActive().Vhc())
            return;

        try {
            await deviceUiProvider.RequestLocalNetwork(uiContext, openSettings: false, cancellationToken).Vhc();
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested) {
            VhLogger.Instance.LogWarning(ex, "Could not ask for the local network.");
        }
    }

    // The pairing page asks to be left open while someone works on their phone, with the remote down.
    // A TV that sleeps then suspends the app and cuts them off. A developer's always-on listener answers
    // to no screen, so it holds none on.
    private Task KeepScreenOn(IAppWebHost host, bool value)
    {
        return AppUiContext.Context is { } uiContext && !host.IsAlwaysOn
            ? app.AppServices.DeviceUiProvider.KeepScreenOn(uiContext, value)
            : Task.CompletedTask;
    }

    private RemoteAccessState BuildRemoteAccessState(IAppWebHost host)
    {
        return new RemoteAccessState {
            IsActive = host.IsActive,
            IsLocalNetworkAllowed = app.AppServices.DeviceUiProvider.IsLocalNetworkAllowed,
            IsAlwaysOn = host.IsAlwaysOn,
            Urls = host.Urls,
            ConnectedDevices = [.. host.ConnectedDevices]
        };
    }
}