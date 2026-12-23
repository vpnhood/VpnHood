using System.Globalization;
using System.Text;
using VpnHood.AppLogic.Api.Exceptions;
using VpnHood.AppUi.Common;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Assets;

namespace VpnHood.AppLogic.Test.Tests;

// An error the API names is said in the person's language, never as the app's own English message.
[TestClass]
[DoNotParallelize] // the language is the process's
public class ErrorMessagesTest
{
    private sealed class WordsStore : IAssetProvider
    {
        private readonly Dictionary<string, string> _files = new() {
            ["locales/en.json"] = """
                { "UNREACHABLE_SERVER_MESSAGE": "No server", "REWARDED_AD_SHOW_ERROR_MSG": "No ad",
                  "LOCAL_NETWORK_NOT_ALLOWED_MSG": "Allow it", "CONNECTION_TIMEOUT_MSG": "Too slow",
                  "UNREACHABLE_SERVER_LOCATION_MESSAGE": "No server here",
                  "UNREACHABLE_SERVER_LOCATION_MESSAGE_WITH_TRY_PREMIUM": "No free server, try premium",
                  "UNREACHABLE_SERVER_LOCATION_MESSAGE_WITH_CHANGE_TO_AUTO": "No server here, try auto" }
                """,
            ["locales/fa.json"] = """
                { "UNREACHABLE_SERVER_MESSAGE": "سروری نیست", "REWARDED_AD_SHOW_ERROR_MSG": "تبلیغی نیست",
                  "CONNECTION_TIMEOUT_MSG": "خیلی کند بود" }
                """,
            ["locales/index.json"] = """["en", "fa"]"""
        };

        public Task<Stream> OpenReadAsync(string assetPath, CancellationToken cancellationToken)
        {
            return _files.TryGetValue(assetPath, out var text)
                ? Task.FromResult<Stream>(new MemoryStream(Encoding.UTF8.GetBytes(text)))
                : throw new AssetNotFoundException(assetPath);
        }
    }

    [TestCleanup]
    public async Task BackToEnglish()
    {
        await Strings.Current.SetCultureAsync(CultureInfo.GetCultureInfo("en"), CancellationToken.None);
    }

    [TestMethod]
    public async Task An_ad_failure_and_an_unfound_server_are_said_in_the_persons_language()
    {
        await Strings.InitAsync(new WordsStore(), CancellationToken.None);
        await Strings.Current.SetCultureAsync(CultureInfo.GetCultureInfo("fa"), CancellationToken.None);

        var ad = ErrorMessages.For(Error(ExceptionType.Ad), new ErrorContext());
        Assert.AreEqual("تبلیغی نیست", Dialog(ad).Text);

        // as an unreachable server is: the diagnosis is offered
        var endPoint = ErrorMessages.For(Error(ExceptionType.EndPointDiscovery), new ErrorContext());
        Assert.AreEqual("سروری نیست", Dialog(endPoint).Text);
        CollectionAssert.Contains(Dialog(endPoint).Actions.ToArray(), ErrorAction.Diagnose);
    }

    // a server or proxy on the local network the system keeps the app from: the button asks for it where the device can
    [TestMethod]
    public async Task A_blocked_local_network_offers_to_allow_it_where_the_device_can_ask()
    {
        await Strings.InitAsync(new WordsStore(), CancellationToken.None);

        var canAsk = ErrorMessages.For(Error(ExceptionType.LocalNetworkNotAllowed),
            new ErrorContext { CanRequestLocalNetwork = true });
        Assert.AreEqual("Allow it", Dialog(canAsk).Text);
        CollectionAssert.AreEqual(new[] { ErrorAction.AllowLocalNetwork }, Dialog(canAsk).Actions.ToArray());

        var cannotAsk = ErrorMessages.For(Error(ExceptionType.LocalNetworkNotAllowed), new ErrorContext());
        Assert.IsEmpty(Dialog(cannotAsk).Actions);
    }

    // The trial's own failure offered the trial again, and no diagnosis: nothing told the person what was wrong. A
    // diagnosis is offered whatever failed, but on what the diagnosis itself reports
    [TestMethod]
    [DataRow(ExceptionType.UnreachableServerLocation, true, "No server here", new[] { ErrorAction.Diagnose })]
    [DataRow(ExceptionType.UnreachableServerLocation, false, "No server here, try auto",
        new[] { ErrorAction.ChangeServerToAuto, ErrorAction.Diagnose })]
    [DataRow(ExceptionType.UnreachableServer, true, "No server", new[] { ErrorAction.Diagnose })]
    [DataRow(ExceptionType.Session, true, "The app's own message", new[] { ErrorAction.Diagnose })]
    public async Task A_failed_trial_offers_a_diagnosis_and_no_other_trial(ExceptionType exceptionType,
        bool isAutoLocation, string text, ErrorAction[] actions)
    {
        await Strings.InitAsync(new WordsStore(), CancellationToken.None);
        var error = Error(exceptionType);
        error.Data["IsAutoLocation"] = isAutoLocation.ToString();
        var context = new ErrorContext { HasVpnProfile = true, CanTryPremium = true, HasPremiumTrialFailed = true };

        var failedTrial = Dialog(ErrorMessages.For(error, context));
        Assert.AreEqual(text, failedTrial.Text);
        CollectionAssert.AreEqual(actions, failedTrial.Actions.ToArray());

        var diagnosed = Dialog(ErrorMessages.For(error, context with { HasDiagnoseRequested = true }));
        CollectionAssert.DoesNotContain(diagnosed.Actions.ToArray(), ErrorAction.Diagnose);
    }

    [TestMethod]
    public async Task Unreachable_free_servers_still_offer_the_trial()
    {
        await Strings.InitAsync(new WordsStore(), CancellationToken.None);
        var error = Error(ExceptionType.UnreachableServerLocation);
        error.Data["IsAutoLocation"] = bool.TrueString;

        var dialog = Dialog(ErrorMessages.For(error, new ErrorContext { HasVpnProfile = true, CanTryPremium = true }));
        Assert.AreEqual("No free server, try premium", dialog.Text);
        CollectionAssert.AreEqual(new[] { ErrorAction.TryPremium }, dialog.Actions.ToArray());
    }

    // An HttpClient's timeout ends its request as a cancel, which the messages took for the person's own and showed
    // nothing for, then said in .NET's English; it is the app's own words, in the person's language. A cancel the
    // person asked for still shows nothing
    [TestMethod]
    public async Task A_request_that_timed_out_is_said_and_a_cancel_is_not()
    {
        await Strings.InitAsync(new WordsStore(), CancellationToken.None);
        await Strings.Current.SetCultureAsync(CultureInfo.GetCultureInfo("fa"), CancellationToken.None);

        // a server that takes the request and never answers
        using var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
        listener.Start();
        using var httpClient = new HttpClient { Timeout = TimeSpan.FromMilliseconds(300) };
        var timeout = await Assert.ThrowsAsync<TaskCanceledException>(() =>
            httpClient.GetAsync($"http://{listener.LocalEndpoint}/", CancellationToken.None));

        // here, and as the error comes over the API
        Assert.AreEqual("خیلی کند بود", Dialog(ErrorMessages.For(timeout, new ErrorContext())).Text);
        var apiError = ApiError.Parse(timeout.ToApiError().ToJson());
        Assert.AreEqual("خیلی کند بود", Dialog(ErrorMessages.For(apiError, new ErrorContext())).Text);
        Assert.IsInstanceOfType<TimeoutException>(apiError.ToException());

        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();
        var cancel = await Assert.ThrowsAsync<OperationCanceledException>(() =>
            httpClient.GetAsync($"http://{listener.LocalEndpoint}/", cts.Token));
        Assert.IsInstanceOfType<ErrorMessage.Ignored>(ErrorMessages.For(cancel, new ErrorContext()));

        // a timeout the app throws with its own message, as a disconnect that did not stop, keeps the message
        var ownTimeout = new TimeoutException("The VPN service did not stop.");
        Assert.AreEqual(ownTimeout.Message, Dialog(ErrorMessages.For(ownTimeout, new ErrorContext())).Text);
        var ownApiError = ApiError.Parse(ownTimeout.ToApiError().ToJson());
        Assert.AreEqual(ownTimeout.Message, Dialog(ErrorMessages.For(ownApiError, new ErrorContext())).Text);
    }

    // the error as it comes over the API: the class name the value stands for, and the app's English message
    private static ApiError Error(ExceptionType exceptionType)
    {
        var typeName = Enum.GetName(exceptionType) + "Exception";
        var apiError = new ApiError { TypeName = typeName, Message = "The app's own message" };
        Assert.AreEqual(exceptionType, apiError.GetExceptionType());
        return apiError;
    }

    private static ErrorMessage.Dialog Dialog(ErrorMessage message)
    {
        Assert.IsInstanceOfType<ErrorMessage.Dialog>(message);
        return (ErrorMessage.Dialog)message;
    }
}
