using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Accounts;
using VpnHood.AppLogic.App.Services.Ads;
using VpnHood.Net.Toolkit.Extensions;

namespace VpnHood.AppLogic.App;

// Providers taken from their head: the account provider where it is disposable and the ad networks', a disabled one or
// one an engine without ads leaves out too, each closed once, whatever another's close does. What a provider made is
// its own to close
internal sealed class AppOwnedProviders : IDisposable
{
    private readonly IReadOnlyList<IDisposable> _providers;
    private bool _disposed;

    public AppOwnedProviders(IAccountProvider? accountProvider, IReadOnlyList<AppAdProviderItem> adProviderItems)
    {
        _providers = adProviderItems
            .Select(x => (object?)x.AdProvider)
            .Prepend(accountProvider)
            .OfType<IDisposable>()
            .Distinct(ReferenceEqualityComparer.Instance)
            .Cast<IDisposable>()
            .ToArray();
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        // a head's own, whose close may throw: one that does leaves none of the others open
        foreach (var provider in _providers)
            provider.TryDispose(LogLevel.Warning);
    }
}
