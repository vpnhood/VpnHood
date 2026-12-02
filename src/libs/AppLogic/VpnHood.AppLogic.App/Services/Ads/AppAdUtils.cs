using VpnHood.AppLogic.Api.Exceptions;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.AppLogic.Abstractions.Ads.AdExceptions;

namespace VpnHood.AppLogic.App.Services.Ads;

internal static class AppAdUtils
{
    public static async Task<bool> IsActiveUi(IUiContext uiContext, bool immediately = true,
        CancellationToken cancellationToken = default)
    {
        if (await uiContext.IsActive().Vhc())
            return true;

        // throw exception if the UI is not available
        if (immediately)
            return false;

        // throw exception if the UI is destroyed, there is no point in waiting for it
        if (await uiContext.IsDestroyed().Vhc())
            return false;

        // wait for the UI to be active
        for (var i = 0; i < 10; i++) {
            await Task.Delay(200, cancellationToken).Vhc();
            if (await uiContext.IsActive().Vhc())
                return true;
        }

        return false;
    }

    public static async Task VerifyActiveUi(IUiContext uiContext, bool immediately = true,
        CancellationToken cancellationToken = default)
    {
        if (!await IsActiveUi(uiContext, immediately, cancellationToken).Vhc())
            throw new ShowAdNoUiException();
    }
}