using System.Text.Json.Serialization;

namespace VpnHood.AppLogic.Api.Settings;

/// <summary>Specifies which proxy the app's VPN connects through.</summary>
/// <remarks>
/// In JSON it is a name; a name this version does not know fails to read. Its numbers are those that files from before
/// the names hold, and still read: 1 was the device's own proxy.
/// </remarks>
[JsonConverter(typeof(JsonStringEnumConverter<AppProxyMode>))]
public enum AppProxyMode
{
    /// <summary>No proxy: the VPN connects directly.</summary>
    NoProxy = 0,

    /// <summary>The proxies the person lists in the app.</summary>
    Manual = 2
}
