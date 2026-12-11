using System.Net;

namespace VpnHood.AppLogic.Api.WebHost.Listeners;

// The device's LAN addresses, best guess first, which a test gives instead
internal interface ILanAddressSource
{
    Task<IReadOnlyList<IPAddress>> ReadLanAddresses();
}
