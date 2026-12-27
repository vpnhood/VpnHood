using VpnHood.AppLogic.Api.Accounts;

namespace VpnHood.AppLogic.Api.WebHost.Controllers;

// A sign-in whose page led the browser of another device back here (AccountController). It goes on at once, whatever becomes of that
// browser, and the UI that the browser then loads, which takes a phone seconds, asks for its result by the same address.
internal sealed class ReturnedSignIn(Uri pageUrl, Task<SignInResult> result)
{
    public Uri PageUrl => pageUrl;
    public Task<SignInResult> Result => result;
}
