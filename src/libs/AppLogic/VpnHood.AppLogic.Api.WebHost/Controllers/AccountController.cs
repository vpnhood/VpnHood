using System.Net;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.WebHost.Helpers;
using HttpMethod = WatsonWebserver.Core.HttpMethod;
using VpnHood.AppLogic.Api.Accounts;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using WatsonWebserver.Core;

namespace VpnHood.AppLogic.Api.WebHost.Controllers;

internal class AccountController(IAccountApi api) : ControllerBase
{
    // Where the page of a sign-in leads the browser of another device back to (SignInOptions.ReturnUrl), under the pairing as
    // every page here. The account backend has the path too, and its page asks the app something by it first.
    private const string SignInReturnPath = "/sign-in-return";
    private const string SignInQuestionName = "challenge";

    private static readonly TimeSpan ReturnedSignInTimeout = TimeSpan.FromMinutes(1);
    private readonly Lock _returnedSignInLock = new();
    private ReturnedSignIn? _returnedSignIn; // until another sign-in or a sign-out: what it says is so no more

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

            if (ctx.IsRemote())
                res = res with { Methods = res.RemoteMethods };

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
            var signInOptions = ctx.ReadJson<SignInOptions>() with { ReturnUrl = ctx.IsRemote() ? GetPageUrl(ctx) : null };
            if (_returnedSignIn is { } returnedSignIn && returnedSignIn.PageUrl == signInOptions.PageUrl) {
                await ctx.SendJson(await returnedSignIn.Result.WaitAsync(ctx.Token).Vhc()).Vhc();
                return;
            }

            _returnedSignIn = null;
            var res = await api.SignIn(signInOptions, ctx.Token).Vhc();
            await ctx.SendJson(res).Vhc();
        });

        mapper.AddStatic(HttpMethod.GET, SignInReturnPath, async ctx => {
            var signIn = GoOnWithSignIn(ctx);
            var nextUrl = ctx.Request.QuerystringExists(SignInQuestionName) ? await FindNextPage(signIn).Vhc() : null;

            // The UI shows who is signed in or what went wrong. It gets the address after "#", which it takes away, so its page
            // loaded again is its page alone
            ctx.Response.Headers.Add("Cache-Control", "no-store");
            ctx.Response.Headers.Add("Referrer-Policy", "no-referrer");
            ctx.Response.Headers.Add("Location", nextUrl?.AbsoluteUri ?? $"/#{ctx.Request.Url.RawWithQuery}");
            await ctx.SendStatus(HttpStatusCode.Found).Vhc();
        });

        mapper.AddStatic(HttpMethod.POST, baseUrl + "sign-out", async ctx => {
            _returnedSignIn = null;
            await api.SignOut(ctx.Token).Vhc();
            await ctx.SendNoContent().Vhc();
        });

        mapper.AddStatic(HttpMethod.DELETE, baseUrl, async ctx => {
            await api.Delete(ctx.Token).Vhc();
            await ctx.SendNoContent().Vhc();
        });
    }

    private Task<SignInResult> GoOnWithSignIn(HttpContextBase ctx)
    {
        var pageUrl = GetPageUrl(ctx);
        var returnedUrl = new Uri(pageUrl, ctx.Request.Url.RawWithQuery);
        lock (_returnedSignInLock) {
            if (_returnedSignIn is { } returnedSignIn && returnedSignIn.PageUrl == returnedUrl)
                return returnedSignIn.Result; // the browser asks again

            var result = SignInOnPage(new SignInOptions {
                ProviderId = AuthProviders.OpenId,
                PageUrl = returnedUrl,
                ReturnUrl = pageUrl
            });

            _returnedSignIn = new ReturnedSignIn(returnedUrl, result);
            return result;
        }
    }

    // On a limit of its own, as the browser's request ends long before; and logged here, as nobody may come to ask how it ended
    private async Task<SignInResult> SignInOnPage(SignInOptions signInOptions)
    {
        using var timeoutCts = new CancellationTokenSource(ReturnedSignInTimeout);
        try {
            return await api.SignIn(signInOptions, timeoutCts.Token).Vhc();
        }
        catch (Exception ex) {
            VhLogger.Instance.Log(ex is OperationCanceledException ? LogLevel.Information : LogLevel.Warning, ex,
                "A sign-in from the browser of another device signed nobody in.");

            throw;
        }
    }

    // The page's address with the app's answer to it, for the browser to go on at once, with no start of the UI between. Null where
    // the app has no answer: the UI says why
    private static async Task<Uri?> FindNextPage(Task<SignInResult> signIn)
    {
        try {
            return (await signIn.Vhc()).PageUrl;
        }
        catch (Exception) {
            return null;
        }
    }

    // the app's page as the browser has it, whose Host the web host has checked (WebHostAccess)
    private static Uri GetPageUrl(HttpContextBase ctx)
    {
        return new Uri($"http://{ctx.Request.RetrieveHeaderValue("Host")}/");
    }
}
