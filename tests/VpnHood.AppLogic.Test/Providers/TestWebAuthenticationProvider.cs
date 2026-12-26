using System.Web;
using VpnHood.AppLogic.Portal;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Net.Toolkit.Storages;

namespace VpnHood.AppLogic.Test.Providers;

/// <summary>The portal's page on a phone of a test: the person on it does at once what the test says.</summary>
/// <param name="answerPage">
/// What the page leads back with, in the query, for the address that the app opened; an exception where it leads nowhere, as
/// where the system ends the app.
/// </param>
/// <param name="storage">Where a sign-in is kept while its page is open, or <see langword="null"/>.</param>
internal sealed class TestWebAuthenticationProvider(Func<Uri, string> answerPage, Storage? storage = null)
    : WebAuthenticationProvider(storage)
{
    public const string Callback = "com.example.shop:/signed-in";
    public override bool IsSupported => HasBrowser;
    public bool HasBrowser { get; init; } = true;
    protected override Uri CallbackUri { get; } = new(Callback);
    public Uri? OpenedUri { get; private set; }

    /// <summary>An address that opened the app with no sign-in waiting.</summary>
    public Uri? LateAnswer { get; set; }

    // whether the sign-in knew what the page led back with as its own answer
    public bool IsAnswerTaken { get; private set; }

    /// <summary>Set to hold each page until it completes, as a person who is still there.</summary>
    public TaskCompletionSource? PageGate { get; set; }
    public TaskCompletionSource PageHeld { get; set; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    protected override async Task<Uri> ShowPage(IUiContext? uiContext, Uri pageUri, Func<Uri, bool> isAnswer,
        CancellationToken cancellationToken)
    {
        OpenedUri = pageUri;
        if (PageGate is { } gate) {
            PageHeld.TrySetResult();
            await gate.Task.WaitAsync(cancellationToken);
        }

        var answer = new Uri($"{Callback}?{answerPage(pageUri)}");
        IsAnswerTaken = isAnswer(answer);
        return answer;
    }

    protected override Uri? TakeLateAnswer()
    {
        var answer = LateAnswer;
        LateAnswer = null;
        return answer;
    }

    public string? GetParameter(string name)
    {
        return HttpUtility.ParseQueryString(OpenedUri?.Query ?? "")[name];
    }
}
