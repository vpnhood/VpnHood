using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Proxies.Management.Abstractions.Options;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Core.Client.VpnServices.Host;

// Reconfigures, one at a time, as the app sends them. The latest that came before the connect made its client is
// kept, and the connect applies it once it is made. Each carries every live setting, so the latest is all
// there is to keep - but for the proxies' reset, which the app sends once: a newer one takes it on. One is kept until
// it is applied, so the reset of one whose apply failed goes on with the next too.
internal class ClientReconfigurer(VpnServiceHost vpnServiceHost)
{
    private readonly AsyncLock _lock = new();
    private ClientReconfigureParams? _missedReconfigureParams;
    private bool _isResetKept; // the proxies' reset of a kept one a connect's start dropped, which its client takes

    // the reconfigure kept, where a test looks
    internal ClientReconfigureParams? KeptParams => _missedReconfigureParams;

    // A connect's start, before it reads the options file, which holds a kept one's settings, newer ones too where the
    // app saved them without a reconfigure, but never its proxies' reset: the reset alone stays, for its client
    public async Task Reset(CancellationToken cancellationToken)
    {
        using var scope = await _lock.LockAsync(cancellationToken).Vhc();
        _isResetKept |= _missedReconfigureParams?.ProxyOptions.ResetStates == true;
        _missedReconfigureParams = null;
    }

    // A reconfigure's settings, onto the client at once, which hands a live setting to its session once it has one.
    // One that comes before the connect has made its client is kept for that client, which takes it once it is made.
    public async Task Reconfigure(ClientReconfigureParams reconfigureParams, CancellationToken cancellationToken)
    {
        using var scope = await _lock.LockAsync(cancellationToken).Vhc();

        // a kept one's reset goes on with this one, whichever way this one goes, and it is kept before its steps below,
        // which can fail: the app sends a reset once
        reconfigureParams = WithKeptReset(_missedReconfigureParams, reconfigureParams);
        if (_isResetKept && !reconfigureParams.ProxyOptions.ResetStates)
            reconfigureParams.ProxyOptions = WithResetStates(reconfigureParams.ProxyOptions);

        _isResetKept = false;
        _missedReconfigureParams = reconfigureParams;

        // the kill switch at once, a session's or a start's: the block is up before the session
        await vpnServiceHost.ReconfigureKillSwitch(reconfigureParams.UseKillSwitch, cancellationToken).Vhc();

        if (vpnServiceHost.Client is not { } client)
            return;

        await ReconfigureClient(client, reconfigureParams, cancellationToken).Vhc();
        _missedReconfigureParams = null;
    }

    // The kept one, onto the client its connect made, before that client connects; not once another connect has
    // replaced it, as one kept since is that connect's. One that fails stays kept for the next reconfigure. With none,
    // a reset kept alone goes onto the proxies, with the options the file holds, which the client took
    public async Task ApplyMissed(VpnHoodClient client, CancellationToken cancellationToken)
    {
        using var scope = await _lock.LockAsync(cancellationToken).Vhc();
        if (vpnServiceHost.Client != client)
            return;

        try {
            if (_missedReconfigureParams is { } missedReconfigureParams) {
                await ReconfigureClient(client, missedReconfigureParams, cancellationToken).Vhc();
                _missedReconfigureParams = null;
            }
            else if (_isResetKept) {
                await ResetProxies(client, cancellationToken).Vhc();
                _isResetKept = false;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            // the connect's own cancel: it goes no further, and its client does not start
            throw;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not apply a reconfigure that came before the client was made.");
        }
    }

    private async Task ResetProxies(VpnHoodClient client, CancellationToken cancellationToken)
    {
        if (client.ProxyConnector is not { } proxyConnector)
            return;

        var serviceOptions = await vpnServiceHost.Context.ServiceOptionsFile.Read(cancellationToken).Vhc();
        await proxyConnector.UpdateOptions(WithResetStates(serviceOptions.ProxyOptions ?? new ProxyOptions()),
            cancellationToken).Vhc();
    }

    // The reconfigure with the proxies' reset of the one kept, where it carries none of its own: the app sends a
    // reset once
    internal static ClientReconfigureParams WithKeptReset(ClientReconfigureParams? keptParams,
        ClientReconfigureParams reconfigureParams)
    {
        if (keptParams?.ProxyOptions.ResetStates == true && !reconfigureParams.ProxyOptions.ResetStates)
            reconfigureParams.ProxyOptions = WithResetStates(reconfigureParams.ProxyOptions);

        return reconfigureParams;
    }

    // the options with the reset, the rest as they are: copied by their JSON, as their properties are init-only
    private static ProxyOptions WithResetStates(ProxyOptions proxyOptions)
    {
        var options = JsonSerializer.SerializeToNode(proxyOptions) as JsonObject ??
                      throw new InvalidOperationException("The proxies' options made no JSON object.");

        options[nameof(ProxyOptions.ResetStates)] = true;
        return options.Deserialize<ProxyOptions>() ??
               throw new InvalidOperationException("The proxies' options could not be copied.");
    }

    private static async Task ReconfigureClient(VpnHoodClient client, ClientReconfigureParams reconfigureParams,
        CancellationToken cancellationToken)
    {
        client.UseTcpForwarding = reconfigureParams.UseTcpForwarding;
        client.DropUdp = reconfigureParams.DropUdp;
        client.DropQuic = reconfigureParams.DropQuic;
        client.ChannelProtocol = reconfigureParams.ChannelProtocol;
        client.UnroutedIpMode = reconfigureParams.UnroutedIpMode;
        client.UnsupportedIpV6Mode = reconfigureParams.UnsupportedIpV6Mode;

        // the usage-data switch, at once: the session's tracker was made with the one at the connect
        if (client.Tracker != null)
            client.Tracker.IsEnabled = reconfigureParams.AllowAnonymousTracker;

        // live-swap the split filter gates to the current folder manifests (rewritten by the app before
        // this request); no-op when the db paths did not change
        await client.NetFilter.Reconfigure(cancellationToken).Vhc();

        if (client.ProxyConnector != null)
            await client.ProxyConnector.UpdateOptions(reconfigureParams.ProxyOptions, cancellationToken).Vhc();
    }
}
