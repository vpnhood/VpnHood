using VpnHood.Core.Client.Abstractions;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.Core.Client.VpnServices.Abstractions;

/// <summary>
/// Represents the writers' lock on the status file the VPN service writes its state to and the app reads, in its
/// config folder as <see cref="ClientOptions.VpnStatusFileName"/>.
/// </summary>
/// <remarks>
/// Each writer, the service and the app, replaces the file whole under the lock, so a writer that looks at the file
/// before it writes is not overtaken by the other's word, which its write would put out. Readers take no lock, as a
/// replace never leaves the file half-written. The lock is a file beside the status, which the OS lets go when its
/// holder's process ends.
/// </remarks>
public static class VpnServiceStatusFile
{
    private const string LockFileName = "vpn.status.lock";
    private static readonly TimeSpan LockTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Takes the writers' lock on the status file in the config folder.</summary>
    /// <param name="configFolder">The VPN service's config folder.</param>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task whose result holds the lock until it is disposed.</returns>
    /// <exception cref="IOException">
    /// The other writer held the lock for 5 seconds, or the lock file cannot be made.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">The process may not make the lock file.</exception>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public static Task<IDisposable> LockAsync(string configFolder, CancellationToken cancellationToken)
    {
        var lockFilePath = Path.Combine(configFolder, LockFileName);
        return FileUtils.WaitOutSharingAsync(() => Task.FromResult<IDisposable>(
            new FileStream(lockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)),
            LockTimeout, cancellationToken);
    }
}
