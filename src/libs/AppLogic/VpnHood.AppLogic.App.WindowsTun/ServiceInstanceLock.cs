using Microsoft.Extensions.Logging;
using VpnHood.Core.Client.Devices.WindowsTun.WinNative;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.App.WindowsTun;

/// <summary>
/// Represents the Windows service's single-instance lock, which the service holds for its whole run, and which a
/// maintenance command run as an administrator takes while the service is stopped, so no daemon starts under it.
/// </summary>
/// <remarks>
/// A named semaphore in an administrators' namespace of the app's own, named by its app id, which a standard user can
/// neither make nor enter, so nobody takes the name first, as anyone could in the Global namespace; and one namespace
/// in every session, where the service runs in session 0 and a daemon started by hand in a person's. A semaphore rather
/// than a mutex, which belongs to the thread that took it and would be let go when that pool thread retires. The kernel
/// drops it with the process, so a crash leaves no stale lock.
/// </remarks>
public sealed class ServiceInstanceLock : IDisposable
{
    private const string SemaphoreName = "instance";

    private readonly AdministratorsNamespace _namespace;
    private readonly Semaphore _semaphore;
    private bool _disposed;

    private ServiceInstanceLock(AdministratorsNamespace administratorsNamespace, Semaphore semaphore)
    {
        _namespace = administratorsNamespace;
        _semaphore = semaphore;
    }

    /// <summary>Takes the lock.</summary>
    /// <param name="appId">The app's ID, which names the lock and its namespace.</param>
    /// <returns>The lock, held until it is disposed or the process ends.</returns>
    /// <exception cref="AnotherInstanceIsRunningException">Another process holds the lock.</exception>
    /// <exception cref="System.ComponentModel.Win32Exception">
    /// Windows refused the administrators' namespace, as for a process that is not elevated.
    /// </exception>
    public static ServiceInstanceLock Take(string appId)
    {
        var administratorsNamespace = AdministratorsNamespace.Open(appId);
        try {
            return new ServiceInstanceLock(administratorsNamespace, TakeSemaphore(administratorsNamespace, appId));
        }
        catch {
            administratorsNamespace.Dispose();
            throw;
        }
    }

    private static Semaphore TakeSemaphore(AdministratorsNamespace administratorsNamespace, string appId)
    {
        Semaphore semaphore;
        try {
            semaphore = administratorsNamespace.CreateSemaphore(SemaphoreName, 1, 1);
        }
        catch (UnauthorizedAccessException ex) {
            // it exists, and belongs to an instance this process may not even open, as an older version's service
            throw new AnotherInstanceIsRunningException($"Another {appId} instance is already running.", ex);
        }

        if (semaphore.WaitOne(TimeSpan.Zero))
            return semaphore;

        semaphore.Dispose();
        throw new AnotherInstanceIsRunningException($"Another {appId} instance is already running.");
    }

    /// <summary>Lets the lock go; a second call does nothing.</summary>
    public void Dispose()
    {
        // the app's quick close may come while its graceful one ends with this
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        // a full count throws, as after a release by another process; the handles go all the same
        // ReSharper disable once AccessToDisposedClosure
        VhInvoker.TryInvoke("release the service's instance lock", LogLevel.Warning, () => _semaphore.Release());
        _semaphore.Dispose();
        _namespace.Dispose();
    }
}
