using System.Net;
using System.Net.Sockets;
using VpnHood.Net.Toolkit.Net;

namespace VpnHood.AppLogic.Api.WebHost.Listeners;

internal class DeviceLanAddressSource : ILanAddressSource
{
    public Task<IReadOnlyList<IPAddress>> ReadLanAddresses()
    {
        return IPAddressUtil.GetLanAddresses(AddressFamily.InterNetwork);
    }
}
