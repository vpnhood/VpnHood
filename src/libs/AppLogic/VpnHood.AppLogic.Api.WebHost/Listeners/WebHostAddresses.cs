using System.Net;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Net;

namespace VpnHood.AppLogic.Api.WebHost.Listeners;

// The addresses a host binds on. The local host's never moves. The remote one's are read every time: a network can
// change under an open screen. Never 0.0.0.0 - the printed address is the contract, and no VPN's tunnel, the app's own
// included, may carry a control page: GetLanAddresses knows a tunnel by its type, whatever the app named its adapter.
// A box with no screen's page, open until its password is set, is never on a public address, as a server's or a
// router's internet side: it is its network's.
internal class WebHostAddresses(bool isRemote, WebHostAccess access, ILanAddressSource lanSource)
{
    // each once, in the device's order: an address twice asked for a listener that never came, every tick
    public async Task<IReadOnlyList<IPAddress>> Read()
    {
        if (!isRemote)
            return [IPAddress.Loopback];

        var lanAddresses = await lanSource.ReadLanAddresses().Vhc();
        var addresses = lanAddresses.Distinct().ToArray();
        return access.UsesPassword ? NonPublicAddresses(addresses) : addresses;
    }

    public static IReadOnlyList<IPAddress> NonPublicAddresses(IReadOnlyList<IPAddress> addresses)
    {
        return addresses.Where(x => IpNetwork.NonPublicNetworks.Any(y => y.Contains(x))).ToArray();
    }
}
