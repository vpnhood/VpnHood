using VpnHood.AppLogic.Api;
using VpnHood.AppLogic.Abstractions.UiContexts;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppLogic.App.ApiImpl;

// Each call's failure in its task, a missing window's too, as the calls that await give theirs: it came at the call,
// before the task.
internal sealed class IntentsApi(VpnHoodApp app) : IIntentsApi
{
    public async Task<bool> RequestQuickLaunch(CancellationToken cancellationToken)
    {
        return await app.AppServices.DeviceUiProvider
            .RequestQuickLaunch(AppUiContext.RequiredContext, cancellationToken).Vhc();
    }

    public async Task<bool> RequestNotification(CancellationToken cancellationToken)
    {
        return await app.AppServices.DeviceUiProvider
            .RequestNotification(AppUiContext.RequiredContext, cancellationToken).Vhc();
    }

    public async Task<bool> RequestLocalNetwork(bool openSettings, CancellationToken cancellationToken)
    {
        return await app.AppServices.DeviceUiProvider
            .RequestLocalNetwork(AppUiContext.RequiredContext, openSettings, cancellationToken).Vhc();
    }

    public async Task RequestUserReview(CancellationToken cancellationToken)
    {
        if (app.AppServices.UserReviewProvider is null)
            throw new NotSupportedException("User review is not supported.");

        await app.AppServices.UserReviewProvider.RequestReview(AppUiContext.RequiredContext, cancellationToken).Vhc();
    }

    // One name, so a second report replaces the first rather than piling up in the device's cache
    public async Task ShareLog(CancellationToken cancellationToken)
    {
        await using var stream = new MemoryStream();
        await app.LogReport.CopyTo(stream, cancellationToken).Vhc();
        await app.AppServices.DeviceUiProvider.ShareFile(AppUiContext.RequiredContext, "report.txt", stream.ToArray(),
            cancellationToken).Vhc();
    }

    public Task OpenKillSwitchSettings(CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        return ApiTask.Run(() =>
            app.AppServices.DeviceUiProvider.OpenKillSwitchSettings(AppUiContext.RequiredContext));
    }

    public Task OpenAlwaysOnSettings(CancellationToken cancellationToken)
    {
        return ApiTask.Run(() =>
            app.AppServices.DeviceUiProvider.OpenAlwaysOnSettings(AppUiContext.RequiredContext));
    }

    public Task OpenSettings(CancellationToken cancellationToken)
    {
        return ApiTask.Run(() =>
            app.AppServices.DeviceUiProvider.OpenSettings(AppUiContext.RequiredContext));
    }

    public Task OpenAppSettings(CancellationToken cancellationToken)
    {
        return ApiTask.Run(() =>
            app.AppServices.DeviceUiProvider.OpenAppSettings(AppUiContext.RequiredContext));
    }

    public Task OpenAppNotificationSettings(CancellationToken cancellationToken)
    {
        return ApiTask.Run(() =>
            app.AppServices.DeviceUiProvider.OpenAppNotificationSettings(AppUiContext.RequiredContext));
    }
}
