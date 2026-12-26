using VpnHood.AppLogic.Api.WebHost.Helpers;
using HttpMethod = WatsonWebserver.Core.HttpMethod;
using VpnHood.AppLogic.Api.Accounts;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppLogic.Api.WebHost.Controllers;

internal class AccountController(IAccountApi api) : ControllerBase
{
    public override void AddRoutes(IRouteMapper mapper)
    {
        const string baseUrl = "/api/account/";

        mapper.AddStatic(HttpMethod.GET, baseUrl, async ctx => {
            var res = await api.Get(ctx.Token).Vhc();
            await ctx.SendJson(res).Vhc();
        });

        mapper.AddStatic(HttpMethod.GET, baseUrl + "password-reset-url", async ctx => {
            var res = await api.GetPasswordResetUrl(ctx.Token).Vhc();
            await ctx.SendJson(res).Vhc();
        });

        mapper.AddStatic(HttpMethod.GET, baseUrl + "sign-in-methods", async ctx => {
            var res = await api.GetSignInMethods(ctx.Token).Vhc();

            // a page that answers on this machine is of no use to a browser on another
            if (ctx.IsRemote())
                res = res with { Methods = res.Methods.Where(x => !x.IsPageOpenedByUi).ToArray() };

            await ctx.SendJson(res).Vhc();
        });

        mapper.AddStatic(HttpMethod.GET, baseUrl + "deletion-url", async ctx => {
            var res = await api.GetDeletionUrl(ctx.Token).Vhc();
            await ctx.SendJson(res).Vhc();
        });

        mapper.AddStatic(HttpMethod.POST, baseUrl + "refresh", async ctx => {
            await api.Refresh(ctx.Token).Vhc();
            await ctx.SendNoContent().Vhc();
        });

        mapper.AddStatic(HttpMethod.POST, baseUrl + "sign-in", async ctx => {
            var signInOptions = ctx.ReadJson<SignInOptions>();
            var res = await api.SignIn(signInOptions, ctx.Token).Vhc();
            await ctx.SendJson(res).Vhc();
        });

        mapper.AddStatic(HttpMethod.POST, baseUrl + "sign-out", async ctx => {
            await api.SignOut(ctx.Token).Vhc();
            await ctx.SendNoContent().Vhc();
        });

        mapper.AddStatic(HttpMethod.DELETE, baseUrl, async ctx => {
            await api.Delete(ctx.Token).Vhc();
            await ctx.SendNoContent().Vhc();
        });
    }
}
