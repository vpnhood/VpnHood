using System.Net;
using System.Text;

namespace VpnHood.AppLogic.Api.WebHost;

// The page a browser gets from a box with no screen before it signs in: a plain form the browser's password manager
// knows, with nothing of the app's page loaded behind it. The app's name, logo and colours, as the page's own loading
// screen has them; every word is encoded here, and the colours come parsed from the theme.
internal static class SignInPage
{
    public static string Create(SignInPageWords words, string appName, string logoUrl, string backgroundColor,
        string accentColor, string language, bool isRightToLeft, bool isWrongPassword, string? passwordResetCommand)
    {
        var html = new StringBuilder();
        html.Append("<!DOCTYPE html>\n");
        html.Append($"<html lang=\"{Encode(language)}\" dir=\"{(isRightToLeft ? "rtl" : "ltr")}\">\n");
        html.Append("<head>\n<meta charset=\"utf-8\">\n");
        html.Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">\n");
        html.Append("<meta name=\"robots\" content=\"noindex\">\n");
        html.Append($"<title>{Encode(appName)}</title>\n");
        html.Append("<style>\n");
        html.Append("html,body{height:100%;margin:0}\n");
        html.Append($"body{{display:flex;align-items:center;justify-content:center;background:{backgroundColor};" +
                    "color:#fff;font-family:system-ui,-apple-system,\"Segoe UI\",Roboto,sans-serif}\n");
        html.Append("form{box-sizing:border-box;width:100%;max-width:360px;padding:24px;display:flex;" +
                    "flex-direction:column;gap:14px;text-align:center}\n");
        html.Append("img{width:72px;height:72px;margin:0 auto}\n");
        html.Append("h1{font-size:22px;margin:4px 0 0}\n");
        html.Append("p{margin:0;font-size:15px;line-height:1.4;opacity:.85}\n");
        html.Append("input{font:inherit;font-size:16px;padding:12px 14px;border-radius:12px;" +
                    "border:1px solid rgba(255,255,255,.35);background:rgba(255,255,255,.08);color:#fff;outline:none}\n");
        html.Append($"input:focus{{border-color:{accentColor}}}\n");
        html.Append("button{font:inherit;font-size:16px;font-weight:600;padding:12px;border:0;border-radius:24px;" +
                    $"background:{accentColor};color:#0b1030;cursor:pointer}}\n");
        html.Append(".error{color:#ffb4b4;opacity:1}\n");
        html.Append(".hint{font-size:13px;opacity:.65}\n");
        html.Append(".hint code{display:block;overflow-wrap:anywhere;margin-top:4px}\n");
        html.Append("</style>\n</head>\n<body>\n");
        html.Append("<form method=\"post\" action=\"/sign-in\">\n");
        html.Append($"<img src=\"{Encode(logoUrl)}\" alt=\"\">\n");
        html.Append($"<h1>{Encode(appName)}</h1>\n");
        html.Append($"<p>{Encode(words.Description)}</p>\n");
        html.Append($"<input type=\"password\" name=\"password\" autocomplete=\"current-password\" required autofocus " +
                    $"aria-label=\"{Encode(words.Password)}\" placeholder=\"{Encode(words.Password)}\">\n");
        if (isWrongPassword)
            html.Append($"<p class=\"error\" role=\"alert\">{Encode(words.WrongPassword)}</p>\n");
        html.Append($"<button type=\"submit\">{Encode(words.Continue)}</button>\n");
        html.Append($"<p class=\"hint\">{Encode(words.ForgotPassword)}");
        if (passwordResetCommand != null)
            html.Append($"<code dir=\"ltr\">{Encode(passwordResetCommand)}</code>");
        html.Append("</p>\n");
        html.Append("</form>\n</body>\n</html>\n");
        return html.ToString();
    }

    private static string Encode(string value)
    {
        return WebUtility.HtmlEncode(value);
    }
}
