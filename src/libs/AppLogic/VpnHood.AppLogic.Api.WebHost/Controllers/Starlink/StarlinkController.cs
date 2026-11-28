using VpnHood.AppLogic.Api.Starlink;
using VpnHood.AppLogic.Api.WebHost.Helpers;
using VpnHood.Net.Toolkit.Extensions;
using HttpMethod = WatsonWebserver.Core.HttpMethod;

namespace VpnHood.AppLogic.Api.WebHost.Controllers.Starlink;

// A paired browser reaches these too: the device it drives keeps the relay and searches its own network.
internal class StarlinkController(IStarlinkApi api) : ControllerBase
{
    public override void AddRoutes(IRouteMapper mapper)
    {
        const string baseUrl = "/api/starlink/";

        mapper.AddParam(HttpMethod.GET, baseUrl + "settings/{vpnProfileId}", async ctx => {
            var vpnProfileId = ctx.GetRouteParameter<Guid>("vpnProfileId");
            var res = await api.GetSettings(vpnProfileId, ctx.Token).Vhc();
            await ctx.SendJson(res).Vhc();
        });

        mapper.AddParam(HttpMethod.PUT, baseUrl + "settings/{vpnProfileId}", async ctx => {
            var vpnProfileId = ctx.GetRouteParameter<Guid>("vpnProfileId");
            var body = ctx.ReadJson<StarlinkSettings>();
            var res = await api.UpdateSettings(vpnProfileId, body, ctx.Token).Vhc();
            await ctx.SendJson(res).Vhc();
        });

        mapper.AddParam(HttpMethod.POST, baseUrl + "find/{vpnProfileId}", async ctx => {
            var vpnProfileId = ctx.GetRouteParameter<Guid>("vpnProfileId");
            var res = await api.FindRouters(vpnProfileId, ctx.Token).Vhc();
            await ctx.SendJson(res).Vhc();
        });

        mapper.AddParam(HttpMethod.POST, baseUrl + "reachable/{vpnProfileId}", async ctx => {
            var vpnProfileId = ctx.GetRouteParameter<Guid>("vpnProfileId");
            var res = await api.IsRelayReachable(vpnProfileId, ctx.Token).Vhc();
            await ctx.SendJson(res).Vhc();
        });
    }
}
