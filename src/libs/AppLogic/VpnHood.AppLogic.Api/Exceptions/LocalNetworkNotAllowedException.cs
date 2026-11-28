namespace VpnHood.AppLogic.Api.Exceptions;

/// <summary>
/// Represents the error of a connect whose server or proxies are all on the local network, which the person has not
/// let the app reach, as Android 17's Nearby devices.
/// </summary>
public class LocalNetworkNotAllowedException()
    : Exception("The server or proxy is on your local network, which the app may reach only once you allow it.");
