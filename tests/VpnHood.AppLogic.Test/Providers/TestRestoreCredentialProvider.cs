using System.Collections.Concurrent;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;

namespace VpnHood.AppLogic.Test.Providers;

/// <summary>
/// The platform's restore-key double: hands out a fixed assertion, or none. A test may hold each call until it lets it
/// go, as a slow platform, or one that never answers a canceled call, and reads the calls in the order they ended.
/// </summary>
internal class TestRestoreCredentialProvider(string? assertionResponseJson) : IRestoreCredentialProvider
{
    public const string CreateCall = "create";
    public const string ClearCall = "clear";

    /// <summary>Set to make a held call ignore its cancel, as Android's Credential Manager may.</summary>
    public bool IsCancelIgnored { get; init; }

    /// <summary>Set to make the clear fail, as a platform that cannot clear the key.</summary>
    public Exception? ClearException { get; init; }

    /// <summary>Set to hold each TryGet until it completes; a cancel ends the wait.</summary>
    public TaskCompletionSource? TryGetGate { get; set; }
    public TaskCompletionSource TryGetHeld { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Set to hold each Create until it completes; a cancel ends the wait.</summary>
    public TaskCompletionSource? CreateGate { get; set; }
    public TaskCompletionSource CreateHeld { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>Set to hold each Clear until it completes; a cancel ends the wait.</summary>
    public TaskCompletionSource? ClearGate { get; set; }
    public TaskCompletionSource ClearHeld { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    /// <summary>The Create and Clear calls, in the order they ended.</summary>
    public ConcurrentQueue<string> EndedCalls { get; } = new();

    public int TryGetCount { get; private set; }
    public int DisposeCount { get; private set; }

    public async Task<string> Create(IUiContext? uiContext, string requestJson, CancellationToken cancellationToken)
    {
        if (CreateGate is { } gate) {
            CreateHeld.TrySetResult();
            await WaitGate(gate, cancellationToken);
        }

        EndedCalls.Enqueue(CreateCall);
        return "{}";
    }

    public async Task<string?> TryGet(IUiContext? uiContext, string requestJson, CancellationToken cancellationToken)
    {
        TryGetCount++;
        if (TryGetGate is { } gate) {
            TryGetHeld.TrySetResult();
            await WaitGate(gate, cancellationToken);
        }

        return assertionResponseJson;
    }

    public async Task Clear(IUiContext? uiContext, CancellationToken cancellationToken)
    {
        if (ClearGate is { } gate) {
            ClearHeld.TrySetResult();
            await WaitGate(gate, cancellationToken);
        }

        if (ClearException != null)
            throw ClearException;

        EndedCalls.Enqueue(ClearCall);
    }

    private Task WaitGate(TaskCompletionSource gate, CancellationToken cancellationToken)
    {
        return IsCancelIgnored ? gate.Task : gate.Task.WaitAsync(cancellationToken);
    }

    public void Dispose()
    {
        DisposeCount++;
    }
}
