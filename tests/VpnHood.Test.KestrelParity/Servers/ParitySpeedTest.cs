namespace VpnHood.Test.KestrelParity.Servers;

// The key our server's speed test runs with, so the probes check the server as it is with the feature on; the reference
// has no such key and answers every one of those paths with its 401
internal static class ParitySpeedTest
{
    public const string Key = "Parity_speed-test-0123456789";
    public const string WrongKey = "Parity_speed-test-0123456788";
}
