using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.Proxies;
using VpnHood.AppLogic.App.DtoConverters;
using VpnHood.AppLogic.App.Services.Proxies;
using VpnHood.Core.Proxies.Management.Abstractions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Generics;
using VpnHood.Net.Toolkit.Utils;
using ProxyEndPoint = VpnHood.AppLogic.Api.Proxies.ProxyEndPoint;
using ProxyEndPointDefaults = VpnHood.AppLogic.Api.Proxies.ProxyEndPointDefaults;
using VpnHood.AppLogic.Api;

namespace VpnHood.AppLogic.App.ApiImpl;

internal sealed class ProxyEndPointsApi(VpnHoodApp app) : IProxyEndPointsApi
{
    private AppProxyEndPointService ProxyEndPointService => app.AppServices.ProxyEndPointService;

    // It ends once the running session has dropped the counts it holds: it saves them at each read of its state, so a
    // list read before that would have them back. A session that cannot be reached leaves the reset as it is
    public async Task ResetStates(CancellationToken cancellationToken)
    {
        await ProxyEndPointService.ResetStates(cancellationToken).Vhc();
        await VhInvoker.TryInvokeAsync("reset the proxies' states in the running session", LogLevel.Warning,
            () => app.ReconfigureVpnService(cancellationToken)).Vhc();
    }

    public Task<ListResult<AppProxyEndPointInfo>> List(
        string? search,
        bool includeSucceeded,
        bool includeFailed,
        bool includeUnknown,
        bool includeDisabled,
        int? recordIndex,
        int? recordCount,
        CancellationToken cancellationToken)
    {
        return ProxyEndPointService.ListProxies(
            search: search,
            includeSucceeded: includeSucceeded,
            includeFailed: includeFailed,
            includeUnknown: includeUnknown,
            includeDisabled: includeDisabled,
            recordIndex: recordIndex,
            recordCount: recordCount,
            cancellationToken: cancellationToken);
    }

    public Task<AppProxyEndPointInfo> Get(string proxyEndPointId, CancellationToken cancellationToken)
    {
        return ProxyEndPointService.Get(proxyEndPointId, cancellationToken);
    }

    // a text it cannot read fails in the task, as the calls that await give their failures
    public Task<AppProxyEndPointInfo> Parse(string text, ProxyEndPointDefaults defaults, CancellationToken cancellationToken)
    {
        return ApiTask.Run(() => {
            var parsed = ProxyEndPointParser.ParseHostToUrl(text, defaults.ToEngine());
            var endpoint = ProxyEndPointParser.FromUrl(parsed);
            return new AppProxyEndPointInfo {
                EndPoint = endpoint.ToAppDto(),
                CountryCode = null
            };
        });
    }

    public Task<AppProxyEndPointInfo> Update(string proxyEndPointId, ProxyEndPoint proxyEndPoint, CancellationToken cancellationToken)
    {
        return ProxyEndPointService.Update(proxyEndPointId, proxyEndPoint, cancellationToken);
    }

    public Task<AppProxyEndPointInfo> Add(ProxyEndPoint proxyEndPoint, CancellationToken cancellationToken)
    {
        return ProxyEndPointService.Add(proxyEndPoint, cancellationToken);
    }

    public Task Delete(string proxyEndPointId, CancellationToken cancellationToken)
    {
        return ProxyEndPointService.Delete(proxyEndPointId, cancellationToken);
    }

    public Task DeleteAll(
        bool deleteSucceeded,
        bool deleteFailed,
        bool deleteUnknown,
        bool deleteDisabled,
        CancellationToken cancellationToken)
    {
        return ProxyEndPointService.DeleteAll(new DeleteAllOptions {
            DeleteSucceeded = deleteSucceeded,
            DeleteFailed = deleteFailed,
            DeleteUnknown = deleteUnknown,
            DeleteDisabled = deleteDisabled
        }, cancellationToken);
    }

    public Task Import(string content, CancellationToken cancellationToken)
    {
        return ProxyEndPointService.Import(content, cancellationToken);
    }

    public Task DisableAllFailed(CancellationToken cancellationToken)
    {
        return ProxyEndPointService.DisableAllFailed(cancellationToken);
    }

    public Task ReloadUrl(CancellationToken cancellationToken)
    {
        return ProxyEndPointService.ReloadUrl(cancellationToken);
    }
}