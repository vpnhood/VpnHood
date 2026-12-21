using VpnHood.Core.Client.Devices.Abstractions.UiContexts;

namespace VpnHood.AppLogic.Test.Providers;

/// <summary>
/// A window that goes to the background and comes back to the front, that may take its time to draw, and that may be gone.
/// </summary>
internal class TestWindowUiContext : IUiContext
{
    public bool IsInFront { get; set; } = true;
    public bool IsGone { get; set; }
    public Task FullyDrawn { get; init; } = Task.CompletedTask;

    public Task<bool> IsActive() => Task.FromResult(IsInFront);
    public Task<bool> IsDestroyed() => Task.FromResult(IsGone);
    public Task WaitForFullyDrawn(CancellationToken cancellationToken) => FullyDrawn.WaitAsync(cancellationToken);
}
