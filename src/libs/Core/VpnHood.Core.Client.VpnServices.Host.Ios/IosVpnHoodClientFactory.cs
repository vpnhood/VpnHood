using VpnHood.Core.Filtering.Abstractions;

namespace VpnHood.Core.Client.VpnServices.Host.Ios;

// The extension's client factory: a connect with null capture is refused before its client is made. iOS completes
// the extension's start only once its adapter applies the tunnel's settings, which null capture never makes, so the
// person would see Connecting for good; the refusal ends the start with its error instead
internal sealed class IosVpnHoodClientFactory : VpnHoodClientFactory
{
    public override Task<VpnHoodClient> Create(VpnHoodClientParams clientParams, NetFilter netFilter,
        CancellationToken cancellationToken)
    {
        if (clientParams.ServiceOptions.ClientOptions.UseNullCapture)
            throw new NotSupportedException(
                "A connect with null capture is not supported on Apple: iOS starts the tunnel only from its adapter.");

        return base.Create(clientParams, netFilter, cancellationToken);
    }
}
