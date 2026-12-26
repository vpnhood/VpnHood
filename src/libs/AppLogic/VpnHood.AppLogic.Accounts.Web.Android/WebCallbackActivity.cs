using Android.Content;

namespace VpnHood.AppLogic.Accounts.Web.Android;

/// <summary>
/// Is what a browser with no Auth Tabs opens at the callback address (<see cref="WebPageActivity"/>). Any page or app may
/// open that address with anything in it: what the sign-in that waits doesn't know as its answer leaves its page as it is.
/// </summary>
/// <remarks>Its filter takes every address of the scheme: Android reads a filter's path only where it names a host.</remarks>
[Activity(Exported = true, NoHistory = true, ExcludeFromRecents = true, Theme = "@android:style/Theme.Translucent.NoTitleBar")]
[IntentFilter([Intent.ActionView],
    Categories = [Intent.CategoryDefault, Intent.CategoryBrowsable],
    DataScheme = "${vhWebSignInScheme}")] // buildTransitive/VpnHood.AppLogic.Accounts.Web.Android.targets
internal sealed class WebCallbackActivity : Activity
{
    public const string CallbackPath = "/signed-in";

    protected override void OnCreate(Bundle? savedInstanceState)
    {
        base.OnCreate(savedInstanceState);
        if (Intent?.Data is { Path: CallbackPath } callbackUri && WebPageActivity.IsExpected(callbackUri)) {
            using var intent = WebPageActivity.CreateAnswerIntent(this, callbackUri);
            StartActivity(intent);
        }

        Finish();
    }
}
