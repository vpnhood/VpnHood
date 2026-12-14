using System.Buffers.Text;
using System.Security.Cryptography;

namespace VpnHood.Core.Common.Tokens;

/// <summary>
/// Provides the speed test key that a server's secret gives.
/// </summary>
/// <remarks>
/// While a server's speed test is on, the server takes this key beside its own speed test key. Every access key
/// carries the server's secret (<see cref="ServerToken.Secret"/>), so an app can run the speed test of its servers, to
/// diagnose its connection to them, with nothing but its access key.
/// </remarks>
public static class SpeedTestKeys
{
    /// <summary>Gets the speed test key that a server's secret gives.</summary>
    /// <param name="serverSecret">The server's secret, as its server token carries it.</param>
    /// <returns>
    /// The key, 22 characters of base64url: the first 16 bytes of an HMAC-SHA256 under the secret, so the key does
    /// not give the secret away.
    /// </returns>
    public static string FromServerSecret(ReadOnlySpan<byte> serverSecret)
    {
        return Base64Url.EncodeToString(HMACSHA256.HashData(serverSecret, "speed-test"u8).AsSpan(0, 16));
    }
}
