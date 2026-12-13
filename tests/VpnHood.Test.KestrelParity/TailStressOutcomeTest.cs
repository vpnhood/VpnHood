using VpnHood.Test.KestrelParity.Probing;

namespace VpnHood.Test.KestrelParity;

// The TLS tail probes' check, apart from the servers: it takes the whole rejection or a reset, and nothing else
[TestClass]
public class TailStressOutcomeTest
{
    private const string Rejection =
        @"HTTP/1.1 431 Request Header Fields Too Large\r\nContent-Length: 0\r\nConnection: close\r\nDate: *\r\n" +
        @"Server: Kestrel\r\n\r\n";

    [TestMethod]
    [DataRow("< " + Rejection + "\n= closed after 0s\n")]
    [DataRow("< " + Rejection + "\n= reset after 0s\n")]
    [DataRow("  (send failed: IOException: reset)\n= reset after 0s\n")]
    [DataRow("= reset after 0s tls-tail[alert]\n")]
    public void Tls_tail_accepts_only_complete_rejection_or_observed_reset(string observation)
    {
        Assert.AreEqual(TailStressOutcome.Accepted, TailStressOutcome.Classify("> tail\n" + observation, Rejection));
    }

    [TestMethod]
    [DataRow(@"< HTTP/1.1 431 Request Header Fields Too Large\r\nContent-Length: 0\r\n" + "\n= reset after 0s\n")]
    [DataRow(@"< HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\nConnection: close\r\n\r\n" + "\n= closed after 0s\n")]
    [DataRow("= closed after 0s\n")]
    [DataRow("< " + Rejection + "\n= open after 3s\n")]
    [DataRow("= error IOException: refused after 0s\n")]
    public void Tls_tail_rejects_partial_or_wrong_replies(string observation)
    {
        Assert.IsNull(TailStressOutcome.Classify("> tail\n" + observation, Rejection));
    }
}
