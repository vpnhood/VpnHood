using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Abstractions.Device;
using VpnHood.AppLogic.Api.Exceptions;
using VpnHood.AppLogic.Api.Starlink;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Common.Tokens;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Storages;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.App.Starlink;

// Each VPN profile's Starlink relay, which the connect reaches instead of the server, as it would a custom server
// address: one file in the storage's starlink folder, by profile ID. The app acts on a relay only while the /starlink
// debug command is set (isEnabled), and a profile's own custom server address wins over it.
internal sealed class AppStarlinkService(Storage storage, IDeviceUiProvider deviceUiProvider, Func<bool> isEnabled)
{
    private const string FileName = "settings.json";
    private static readonly TimeSpan ReachTimeout = TimeSpan.FromSeconds(3);
    private readonly Lock _lock = new();
    private Dictionary<Guid, StarlinkSettings>? _profiles;

    // where the search listens and asks, and for how long: MNDP's own port and broadcasts, unless a test points it at a
    // router of its own
    internal MndpOptions MndpOptions { get; set; } = new();

    public StarlinkSettings GetSettings(Guid vpnProfileId)
    {
        lock (_lock)
            return JsonUtils.JsonClone(Profiles.GetValueOrDefault(vpnProfileId) ?? new StarlinkSettings());
    }

    public StarlinkSettings UpdateSettings(Guid vpnProfileId, StarlinkSettings settings)
    {
        var newSettings = new StarlinkSettings {
            Mode = settings.Mode,
            RemoteAddress = Validate(settings.RemoteAddress),
            LocalAddress = Validate(settings.LocalAddress),
            IsAutoFindEnabled = settings.IsAutoFindEnabled,
            Router = settings.Router
        };

        lock (_lock) {
            Profiles[vpnProfileId] = newSettings;
            Save();
        }

        return JsonUtils.JsonClone(newSettings);
    }

    // The page's search: every router that answers in the whole wait. For a local relay with Auto Find on, the router
    // picked before at its address of the moment, or with none picked, the only one that answered, saved; a choice among
    // several is the person's, on the page.
    public async Task<StarlinkFindResult> FindRouters(Guid vpnProfileId, CancellationToken cancellationToken)
    {
        var routers = await MndpDiscovery.FindRouters(MndpOptions, isWanted: null, cancellationToken).Vhc();
        var settings = GetSettings(vpnProfileId);
        var pickable = routers.Where(x => IsPickable(settings, x)).ToArray();
        if (settings is { Mode: StarlinkMode.Local, IsAutoFindEnabled: true } &&
            (settings.Router != null || pickable.Length == 1) && pickable.FirstOrDefault() is { } router)
            settings = SavePick(vpnProfileId, router);

        return new StarlinkFindResult {
            Routers = routers.Select(ToInfo).ToArray(),
            Settings = settings
        };
    }

    // Before the connect makes its options: a local relay with Auto Find on is looked for again, so a router whose address
    // changed is reached at its new one, and the local network is asked for where the relay is on it. A router that does
    // not answer leaves its last address; with none ever found, the connect fails rather than going around the relay.
    public async Task PrepareForConnect(IUiContext? uiContext, VpnProfileInfo profileInfo,
        CancellationToken cancellationToken)
    {
        if (!IsActive(profileInfo))
            return;

        var settings = GetSettings(profileInfo.VpnProfileId);
        switch (settings.Mode) {
            case StarlinkMode.Remote:
                var remoteAddress = settings.RemoteAddress ??
                                    throw new InvalidOperationException("The Starlink relay has no address.");
                await EnsureLocalNetwork(uiContext, remoteAddress, cancellationToken).Vhc();
                return;

            case StarlinkMode.Local:
                if (settings.IsAutoFindEnabled) {
                    await EnsureLocalNetwork(uiContext, address: null, cancellationToken).Vhc();
                    var routers = await MndpDiscovery
                        .FindRouters(MndpOptions, x => IsPickable(settings, x), cancellationToken).Vhc();
                    if (Pick(settings, routers) is { } router)
                        settings = SavePick(profileInfo.VpnProfileId, router);
                    else
                        VhLogger.Instance.LogWarning(
                            "The Starlink relay did not answer. The connect tries its last address, if any.");
                }

                var localAddress = settings.LocalAddress ??
                                   throw new InvalidOperationException("No MikroTik router answered on this network.");
                await EnsureLocalNetwork(uiContext, localAddress, cancellationToken).Vhc();
                return;
        }
    }

    // The relay's address, which the connect takes as the server's: the server's own port where the address has none
    // (GetServerPort). Null where the profile has no relay, or none it can use.
    public IPEndPoint[]? GetServerEndPoints(VpnProfileInfo profileInfo, Token token)
    {
        if (!IsActive(profileInfo))
            return null;

        var settings = GetSettings(profileInfo.VpnProfileId);
        var address = settings.Mode switch {
            StarlinkMode.Remote => settings.RemoteAddress,
            StarlinkMode.Local => settings.LocalAddress,
            _ => null
        };

        return address == null ? null : [ParseAddress(address, GetServerPort(token))];
    }

    // A TCP connection to the relay, as the connect's would be: a refusal is the relay's own answer, so the network got
    // there; a wait that runs out, or no way there, is not.
    public async Task<bool> IsRelayReachable(Guid vpnProfileId, Token token, CancellationToken cancellationToken)
    {
        var settings = GetSettings(vpnProfileId);
        var address = settings.Mode switch {
            StarlinkMode.Remote => settings.RemoteAddress,
            StarlinkMode.Local => settings.LocalAddress,
            _ => null
        };

        if (address == null)
            return false;

        var endPoint = ParseAddress(address, GetServerPort(token));
        using var tcpClient = new TcpClient(endPoint.AddressFamily);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeoutCts.CancelAfter(ReachTimeout);
        try {
            await tcpClient.ConnectAsync(endPoint, timeoutCts.Token).Vhc();
            return true;
        }
        catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionRefused) {
            return true;
        }
        catch (Exception ex) when (ex is SocketException ||
                                   (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested)) {
            VhLogger.Instance.LogDebug(ex, "The Starlink relay is not reachable. EndPoint: {EndPoint}",
                VhLogger.Format(endPoint));
            return false;
        }
    }

    // The port a relay address with none takes, the server's own: its host name's, where the token connects by name,
    // else its first address's; 443 where the token names neither, as for a custom server address.
    private static int GetServerPort(Token token)
    {
        return token.ServerToken.HostPort > 0
            ? token.ServerToken.HostPort
            : token.ServerToken.HostEndPoints?.FirstOrDefault(x => x.Port > 0)?.Port ?? 443;
    }

    private bool IsActive(VpnProfileInfo profileInfo)
    {
        return isEnabled() && profileInfo is not { IsCustomServerEndpointsEnabled: true, CustomServerEndpoints.Length: > 0 };
    }

    // The search's broadcast and a relay on the local network both need it (Android 17's Nearby devices); asked where a
    // window can answer, else the connect fails as one to a server there would.
    private async Task EnsureLocalNetwork(IUiContext? uiContext, string? address, CancellationToken cancellationToken)
    {
        if (deviceUiProvider.IsLocalNetworkAllowed)
            return;

        if (address != null && !IpNetwork.LocalNetworks.Any(x => x.Contains(ParseAddress(address, 0).Address)))
            return;

        if (deviceUiProvider.IsRequestLocalNetworkSupported && uiContext != null && await uiContext.IsActive().Vhc() &&
            await deviceUiProvider.RequestLocalNetwork(uiContext, openSettings: false, cancellationToken).Vhc())
            return;

        throw new LocalNetworkNotAllowedException();
    }

    // The router a connect's Auto Find takes: the one picked before, by its MAC, wherever its address went; with none
    // picked, the first with an address. A picked router that is missing is not swapped for another.
    private static MndpRouter? Pick(StarlinkSettings settings, IReadOnlyList<MndpRouter> routers)
    {
        return routers.FirstOrDefault(x => IsPickable(settings, x));
    }

    private static bool IsPickable(StarlinkSettings settings, MndpRouter router)
    {
        return router.IpAddress != null &&
               (settings.Router == null ||
                string.Equals(FormatMac(router.MacAddress), settings.Router.MacAddress, StringComparison.OrdinalIgnoreCase));
    }

    private StarlinkSettings SavePick(Guid vpnProfileId, MndpRouter router)
    {
        lock (_lock) {
            var settings = Profiles.GetValueOrDefault(vpnProfileId) ?? new StarlinkSettings();
            settings.LocalAddress = router.IpAddress?.ToString();
            settings.Router = ToInfo(router);
            Profiles[vpnProfileId] = settings;
            Save();
            return JsonUtils.JsonClone(settings);
        }
    }

    private static string? Validate(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
            return null;

        address = address.Trim();
        ParseAddress(address, 0);
        return address;
    }

    private static IPEndPoint ParseAddress(string address, int defaultPort)
    {
        if (!IPEndPoint.TryParse(address, out var endPoint))
            throw new ArgumentException(
                $"The Starlink relay's address is not an IP address with or without a port. Address: {address}",
                nameof(address));

        return endPoint.Port == 0 ? new IPEndPoint(endPoint.Address, defaultPort) : endPoint;
    }

    private static string FormatMac(PhysicalAddress macAddress)
    {
        return string.Join(':', macAddress.GetAddressBytes().Select(x => x.ToString("X2")));
    }

    private static MikroTikRouterInfo ToInfo(MndpRouter router)
    {
        return new MikroTikRouterInfo {
            MacAddress = FormatMac(router.MacAddress),
            IpAddress = router.IpAddress,
            Identity = router.Identity,
            Board = router.Board,
            Version = router.Version,
            InterfaceName = router.InterfaceName
        };
    }

    // read once, under the lock; a file that cannot be read is no relay for any profile
    private Dictionary<Guid, StarlinkSettings> Profiles {
        get {
            if (_profiles != null)
                return _profiles;

            try {
                var json = storage.Read(FileName);
                _profiles = json == null ? [] : JsonUtils.Deserialize<Dictionary<Guid, StarlinkSettings>>(json);
            }
            catch (Exception ex) {
                VhLogger.Instance.LogWarning(ex, "Could not read the Starlink settings.");
                _profiles = [];
            }

            return _profiles;
        }
    }

    private void Save()
    {
        storage.Write(FileName, JsonSerializer.Serialize(Profiles));
    }
}
