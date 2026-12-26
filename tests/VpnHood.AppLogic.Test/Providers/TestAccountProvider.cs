using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.Abstractions.Billing;

namespace VpnHood.AppLogic.Test.Providers;

internal class TestAccountProvider : IAccountProvider, IDisposable
{
    public Account? Account { get; set; }
    public int DeleteAccountCalls { get; private set; }
    public int DisposeCount { get; private set; }

    public int GetAccountCalls { get; private set; }
    public IReadOnlyList<string> ProductIds { get; set; } = ["test_plan_1m"];
    public TestAuthenticationProvider TestAuthenticationProvider { get; } = new();
    public TestBillingProvider TestBillingProvider { get; } = new();
    public TestOrderProcessor TestOrderProcessor { get; }

    public IAuthenticationProvider AuthenticationProvider => TestAuthenticationProvider;

    public AppBilling? Billing { get; }

    public TestAccountProvider()
    {
        TestOrderProcessor = new TestOrderProcessor(TestAuthenticationProvider);
        Billing = new AppBilling {
            Provider = TestBillingProvider,
            OrderProcessor = TestOrderProcessor
        };
    }

    public Task<IReadOnlyList<string>> GetProductIds(CancellationToken cancellationToken)
    {
        return Task.FromResult(ProductIds);
    }

    /// <summary>Set to hold the answer until the test ends it, as a slow portal does; a cancel ends the wait.</summary>
    public TaskCompletionSource? GetAccountEnd { get; set; }
    public TaskCompletionSource GetAccountHeld { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Set to make the read fail the way a network outage does.</summary>
    public Exception? GetAccountException { get; set; }

    public async Task<Account?> GetAccount(CancellationToken cancellationToken)
    {
        GetAccountCalls++;
        if (GetAccountEnd is { } getAccountEnd) {
            GetAccountHeld.TrySetResult();
            await getAccountEnd.Task.WaitAsync(cancellationToken);
        }

        if (GetAccountException != null)
            throw GetAccountException;

        // an account provider answers for the SIGNED-IN person: no session, no account
        // (PortalAccountProvider.GetAccount returns null the same way)
        return TestAuthenticationProvider.UserId == null ? null : Account;
    }

    public List<string?> SetAccessCodeCalls { get; } = [];

    /// <summary>Set to make the upload fail the way a network outage does.</summary>
    public Exception? SetAccessCodeException { get; set; }

    /// <summary>The uploaded code, as the portal's single slot would hold it.</summary>
    public string? UploadedAccessCode { get; private set; }

    /// <summary>The uploads the portal took, each with the account whose credential carried it.</summary>
    public List<TestAccessCodeUpload> AccessCodeUploads { get; } = [];

    /// <summary>Set to hold each upload at the portal until the test completes it.</summary>
    public TaskCompletionSource? SetAccessCodeGate { get; set; }

    /// <summary>Completes when an upload is held at <see cref="SetAccessCodeGate"/>.</summary>
    public TaskCompletionSource SetAccessCodeHeld { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Completes when an upload has ended, as the portal answered it or its caller stopped it.</summary>
    public TaskCompletionSource SetAccessCodeEnded { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>
    /// Stands in for the portal's slot and ranking (keyring plan §2, §5). Nothing is ordered by time:
    /// whichever upload arrives last wins, which is the whole protocol.
    /// </summary>
    public async Task SetAccessCode(string? accessCode, CancellationToken cancellationToken)
    {
        try {
            await SetAccessCodeCore(accessCode, cancellationToken);
        }
        finally {
            SetAccessCodeEnded.TrySetResult();
        }
    }

    private async Task SetAccessCodeCore(string? accessCode, CancellationToken cancellationToken)
    {
        SetAccessCodeCalls.Add(accessCode);
        if (SetAccessCodeException != null)
            throw SetAccessCodeException;

        // an upload the test holds at the portal, until it lets it land or its caller stops it
        if (SetAccessCodeGate is { } gate) {
            SetAccessCodeHeld.TrySetResult();
            await gate.Task.WaitAsync(cancellationToken);
        }

        // it lands under the credential of whoever is signed in by then, never under none, as the portal's provider
        if (TestAuthenticationProvider.UserId == null)
            throw new InvalidOperationException("Nobody is signed in, so the access code goes to no account.");

        var account = Account ?? throw new InvalidOperationException("There is no account to upload to.");
        UploadedAccessCode = accessCode;
        AccessCodeUploads.Add(new TestAccessCodeUpload(TestAuthenticationProvider.UserId, accessCode));
        // typing a code is saying "use this", so it is also the whole of Retry: writing a code puts
        // it back in the ranking (keyring plan §4)
        if (accessCode != null)
            RejectedCodes.Remove(accessCode);
        RankAccessCode(account);
    }

    /// <summary>
    /// Sets the code an earlier upload of the account's left at the portal, as a test sets it up before anyone signs
    /// in.
    /// </summary>
    public void SeedAccessCode(string accessCode)
    {
        var account = Account ?? throw new InvalidOperationException("There is no account to upload to.");
        UploadedAccessCode = accessCode;
        RejectedCodes.Remove(accessCode);
        RankAccessCode(account);
    }

    /// <summary>The codes this account has had refused, as the portal keeps them: per account, and
    /// covering every entry holding that string, because identical codes are the same credential.</summary>
    public HashSet<string> RejectedCodes { get; } = [];

    public List<string> ReportedRejections { get; } = [];

    /// <summary>
    /// Stands in for the portal's eligibility bit (keyring plan §4). Applied only while the report
    /// is still about the account's CURRENT code, so a refusal overtaken by a different code does
    /// nothing at all.
    /// </summary>
    public Task ReportAccessCodeRejected(string accessCode, CancellationToken cancellationToken)
    {
        ReportedRejections.Add(accessCode);

        if (Account is { } account && account.AccessCodeInfo?.AccessCode == accessCode) {
            RejectedCodes.Add(accessCode);
            RankAccessCode(account);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// What the account serves: a store subscription's own code first, else the upload — refused or
    /// not. A refusal DEMOTES a code behind everything else the account holds, but never takes it
    /// away (keyring plan §4), and this account holds exactly one, so its turn comes round every
    /// time. Deterministic, with no dates in it (§2).
    /// </summary>
    private void RankAccessCode(Account account)
    {
        if (account.Subscription != null)
            return;

        account.AccessCodeInfo = UploadedAccessCode == null
            ? null
            : new AccessCodeInfo { AccessCode = UploadedAccessCode };
    }

    /// <summary>The page where the account is deleted, as of a backend whose sign-in is a page of its own.</summary>
    public Uri? DeletionUrl { get; set; }

    public Task<Uri?> GetDeletionUrl(CancellationToken cancellationToken)
    {
        return Task.FromResult(DeletionUrl);
    }

    /// <summary>Set to make the backend refuse the deletion (the portal's "deletion_blocked").</summary>
    public Exception? DeleteAccountException { get; set; }

    /// <summary>Called as the portal has accepted a deletion, before its answer is back.</summary>
    public Action? DeleteAccountAccepted { get; set; }

    public Task DeleteAccount(CancellationToken cancellationToken)
    {
        DeleteAccountCalls++;
        if (DeleteAccountException != null)
            return Task.FromException(DeleteAccountException);

        Account = null;
        DeleteAccountAccepted?.Invoke();
        return Task.CompletedTask;
    }

    // the app's close, as of the head's provider it owns
    public void Dispose()
    {
        DisposeCount++;
    }
}
