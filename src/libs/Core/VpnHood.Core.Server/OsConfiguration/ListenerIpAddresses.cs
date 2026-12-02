using System.Collections.Concurrent;
using System.Net;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.Core.Server.OsConfiguration;

// Adds the listeners' addresses the OS lacks, and removes the ones it added on close. A failed add throws, for the
// service to say; a failed removal is only logged, as a close goes on
internal class ListenerIpAddresses(IOsConfigurationProvider osConfigurationProvider) : IDisposable
{
    private readonly ConcurrentDictionary<IPAddress, string> _ipAddresses = [];
    private readonly Lock _closeLock = new();
    private bool _disposed;

    public async Task Add(IPAddress ipAddress, string? interfaceName, CancellationToken cancellationToken)
    {
        // a listener on any address needs none added, so no interface is looked up for it: a
        // container has no tool to find one
        if (ipAddress.Equals(IPAddress.Any) || ipAddress.Equals(IPAddress.IPv6Any))
            return;

        // find default interface name
        if (interfaceName == "*" || string.IsNullOrEmpty(interfaceName)) {
            var interfaceNames = await osConfigurationProvider.GetInterfaceNames(cancellationToken).Vhc();
            interfaceName = interfaceNames.FirstOrDefault() ??
                            throw new Exception("Could not find the default network interface name.");
        }

        // remove already added ip address if it belongs to different interface; nothing moved for a canceled add
        cancellationToken.ThrowIfCancellationRequested();
        if (_ipAddresses.TryGetValue(ipAddress, out var oldInterfaceName)) {
            if (oldInterfaceName == interfaceName)
                return;

            await Remove(ipAddress).Vhc();
        }

        // add new ip address if it does not exist in the system
        if (await osConfigurationProvider.IpAddressExists(ipAddress, cancellationToken).Vhc())
            return;

        VhLogger.Instance.LogInformation("Adding IP address to system. IP: {IP}, InterfaceName: {interfaceName}",
            ipAddress, interfaceName);

        // once begun, the add runs to its end (IOsConfigurationProvider), so a cancel never leaves an address added and
        // not tracked
        await osConfigurationProvider.AddIpAddress(ipAddress, interfaceName, cancellationToken).Vhc();

        // removed at once if a close came meanwhile: it removed only what it found
        if (!Track(ipAddress, interfaceName))
            await Remove(ipAddress).Vhc();
    }

    // false once closed
    private bool Track(IPAddress ipAddress, string interfaceName)
    {
        lock (_closeLock) {
            _ipAddresses.TryAdd(ipAddress, interfaceName);
            return !_disposed;
        }
    }

    // A close's, with no token: the removal runs to its end on the provider's own limit, as one cut would leave an address
    // put back as kept but gone. Never throws.
    private async Task Remove(IPAddress ipAddress)
    {
        // taken out first, as both of the server's closes may run at once; put back if it stays on the system
        if (!_ipAddresses.TryRemove(ipAddress, out var interfaceName))
            return;

        try {
            VhLogger.Instance.LogInformation(
                "Removing IP address from system. IP: {IP}, InterfaceName: {interfaceName}",
                ipAddress, interfaceName);

            await osConfigurationProvider.RemoveIpAddress(ipAddress, interfaceName, CancellationToken.None).Vhc();
        }
        catch (Exception ex) {
            _ipAddresses.TryAdd(ipAddress, interfaceName);
            VhLogger.Instance.LogWarning(ex,
                "Could not remove IP address from system. IP: {IP}, InterfaceName: {interfaceName}",
                ipAddress, interfaceName);
        }
    }

    /// <summary>
    /// Removes the addresses it added, and from here each one an add under way adds, once added. Never throws.
    /// </summary>
    /// <returns>A task that represents the asynchronous operation.</returns>
    // the server's graceful close; its quick close is Dispose
    public async Task RemoveAll()
    {
        lock (_closeLock)
            _disposed = true;

        foreach (var ipAddress in _ipAddresses.Keys.ToArray())
            await Remove(ipAddress).Vhc();
    }

    // The server's quick close (rule 13): it starts the removals and waits for none, each command running from its
    // start; a failure is logged. An add that ends after this removes its address itself
    public void Dispose()
    {
        lock (_closeLock)
            _disposed = true;

        foreach (var ipAddress in _ipAddresses.Keys.ToArray())
            _ = Remove(ipAddress);
    }
}
