using System.IO.Compression;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Common.Tokens;
using VpnHood.Core.Server;
using VpnHood.Core.Server.Access.Configurations;
using VpnHood.Core.Server.ProbeResistance;
using VpnHood.Core.Server.SpeedTests;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Test.Providers;

namespace VpnHood.Test.Tests.Servers;

// The speed test answers a request that names its key, and nothing else: to any other request the server stays
// Kestrel behind a JWT check, so a probe can't tell the feature is there
[TestClass]
public class SpeedTestTest : TestBase
{
    private const string Key = "Speed-test_key-0123456789";
    private static readonly byte[] ServerSecret = "a server secret!"u8.ToArray();

    private const string Unauthorized =
        "HTTP/1.1 401 Unauthorized\r\nContent-Length: 0\r\nDate: *\r\nServer: Kestrel\r\nWWW-Authenticate: Bearer\r\n\r\n";

    [TestMethod]
    [DataRow("GET /speedtest/ HTTP/1.1\r\nHost: x\r\n\r\n")]
    [DataRow("GET /speedtest/Speed-test_key-0123456788/ HTTP/1.1\r\nHost: x\r\n\r\n")] // one character off
    [DataRow("GET /speedtest/SPEED-TEST_KEY-0123456789/ping HTTP/1.1\r\nHost: x\r\n\r\n")] // the key's case is its own
    [DataRow("GET /speedtest/Speed-test_key-012345678/download?bytes=1 HTTP/1.1\r\nHost: x\r\n\r\n")] // its prefix
    [DataRow("POST /speedtest/x/upload HTTP/1.1\r\nHost: x\r\nContent-Length: 3\r\n\r\nabc")]
    [DataRow("GET /downloads/random HTTP/1.1\r\nHost: x\r\n\r\n")] // the old random download, keyless, is gone
    public async Task A_request_without_the_key_gets_the_web_fronts_401(string request)
    {
        await using var server = await CreateServer(Key);
        using var tcpClient = new TcpClient();
        await using var stream = await Connect(server, tcpClient);

        await stream.WriteAsync(Encoding.ASCII.GetBytes(request), TestCt);
        Assert.AreEqual(Unauthorized, WithoutDate(await ReadHead(stream)));
    }

    // a key that breaks the rules turns the speed test off, not the server, which a failed configuration would stop
    [TestMethod]
    [DataRow(null)]
    [DataRow("")]
    [DataRow("123")]
    [DataRow("Speed.test.key")]
    [DataRow("Speed+test+key+0123456789")]
    public async Task Without_a_valid_key_the_server_runs_with_no_speed_test(string? key)
    {
        await using var server = await CreateServer(key);
        using var tcpClient = new TcpClient();
        await using var stream = await Connect(server, tcpClient);

        await stream.WriteAsync(Encoding.ASCII.GetBytes($"GET /speedtest/{key ?? Key}/ HTTP/1.1\r\nHost: x\r\n\r\n"),
            TestCt);
        Assert.AreEqual(Unauthorized, WithoutDate(await ReadHead(stream)));
    }

    // how long a key is, and so how guessable, is its operator's choice (owner, 2026-12-14: "they even can have 1234")
    [TestMethod]
    public async Task A_short_key_serves_the_speed_test()
    {
        await using var server = await CreateServer("1234");
        using var tcpClient = new TcpClient();
        await using var stream = await Connect(server, tcpClient);

        var ping = await Exchange(stream, "GET /speedtest/1234/ping HTTP/1.1\r\nHost: x\r\n\r\n");
        StringAssert.StartsWith(ping.Head, "HTTP/1.1 200 OK\r\n");
    }

    [TestMethod]
    public async Task The_page_and_its_endpoints_answer_on_one_kept_connection()
    {
        await using var server = await CreateServer(Key);
        using var tcpClient = new TcpClient();
        await using var stream = await Connect(server, tcpClient);

        // the page, its address with or without the slash; nothing on it names us, as a reseller's users see it too
        var page = await Exchange(stream, $"GET /speedtest/{Key} HTTP/1.1\r\nHost: x\r\n\r\n");
        StringAssert.StartsWith(page.Head, "HTTP/1.1 200 OK\r\n");
        StringAssert.Contains(page.Head, "\r\nContent-Type: text/html; charset=utf-8\r\n");
        StringAssert.Contains(page.Head, "\r\nCache-Control: no-store\r\n");
        StringAssert.Contains(page.Head, "\r\nReferrer-Policy: no-referrer\r\n");
        var html = Encoding.UTF8.GetString(page.Body);
        StringAssert.Contains(html, ">Speed test</title>");
        Assert.DoesNotContain("vpnhood", html.ToLowerInvariant());
        Assert.AreEqual(page.Body.Length,
            (await Exchange(stream, $"GET /speedtest/{Key}/ HTTP/1.1\r\nHost: x\r\n\r\n")).Body.Length);

        var ping = await Exchange(stream, $"GET /speedtest/{Key}/ping HTTP/1.1\r\nHost: x\r\n\r\n");
        StringAssert.StartsWith(ping.Head, "HTTP/1.1 200 OK\r\nContent-Length: 0\r\n");

        var download = await Exchange(stream,
            $"GET /speedtest/{Key}/download?bytes=300000&r=1 HTTP/1.1\r\nHost: x\r\n\r\n");
        StringAssert.Contains(download.Head, "\r\nContent-Type: application/octet-stream\r\n");
        Assert.AreEqual(300_000, download.Body.Length);

        var upload = await Exchange(stream,
            $"POST /speedtest/{Key}/upload HTTP/1.1\r\nHost: x\r\nContent-Length: 200000\r\n\r\n", new byte[200_000]);
        Assert.AreEqual("{\"bytes\":200000}", Encoding.ASCII.GetString(upload.Body));

        // the connection goes on to the next request, as any kept by Kestrel
        var next = await Exchange(stream, "GET / HTTP/1.1\r\nHost: x\r\n\r\n");
        StringAssert.StartsWith(next.Head, "HTTP/1.1 401 Unauthorized\r\n");
    }

    [TestMethod]
    [DataRow("gzip, deflate, br, zstd", true)]
    [DataRow("br, GZIP;q=0.5", true)]
    [DataRow("br, gzip;q=0", false)]
    [DataRow("identity", false)]
    public async Task The_page_comes_compressed_to_a_browser_that_takes_gzip(string acceptEncoding, bool isCompressed)
    {
        await using var server = await CreateServer(Key);
        using var tcpClient = new TcpClient();
        await using var stream = await Connect(server, tcpClient);

        var plain = await Exchange(stream, $"GET /speedtest/{Key}/ HTTP/1.1\r\nHost: x\r\n\r\n");
        var page = await Exchange(stream,
            $"GET /speedtest/{Key}/ HTTP/1.1\r\nHost: x\r\nAccept-Encoding: {acceptEncoding}\r\n\r\n");
        Assert.AreEqual(isCompressed, page.Head.Contains("\r\nContent-Encoding: gzip\r\n", StringComparison.Ordinal));
        CollectionAssert.AreEqual(plain.Body, isCompressed ? await Decompress(page.Body) : page.Body);
    }

    // the page's script stops at a word it can't find, and fills in nothing for a {value} a language misspells
    [TestMethod]
    public async Task The_page_has_every_word_in_every_language()
    {
        await using var server = await CreateServer(Key);
        using var tcpClient = new TcpClient();
        await using var stream = await Connect(server, tcpClient);

        var page = await Exchange(stream, $"GET /speedtest/{Key}/ HTTP/1.1\r\nHost: x\r\n\r\n");
        var html = Encoding.UTF8.GetString(page.Body);
        var json = Regex.Match(html, "<script id=\"words\"[^>]*>(.+?)</script>", RegexOptions.Singleline).Groups[1].Value;
        var languages = JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, string>>>(json) ??
                        throw new AssertFailedException("The page has no words.");

        var english = languages["en"];
        foreach (var (language, words) in languages) {
            CollectionAssert.AreEquivalent(english.Keys.ToArray(), words.Keys.Except(["dir", "locale"]).ToArray(),
                language);

            foreach (var (name, word) in english)
                CollectionAssert.AreEquivalent(GetValues(word), GetValues(words[name]), $"{language}: {name}");
        }

        var used = Regex.Matches(html, "data-text=\"(\\w+)\"").Concat(Regex.Matches(html, "word\\('(\\w+)'"));
        Assert.IsEmpty(used.Select(x => x.Groups[1].Value).Except(english.Keys));
    }

    // curl asks before an upload over 1 MB and waits a second for the answer, which would slow its measure
    [TestMethod]
    public async Task An_upload_that_asks_to_continue_is_told_to()
    {
        await using var server = await CreateServer(Key);
        using var tcpClient = new TcpClient();
        await using var stream = await Connect(server, tcpClient);

        await stream.WriteAsync(Encoding.ASCII.GetBytes($"POST /speedtest/{Key}/upload HTTP/1.1\r\nHost: x\r\n" +
                                                        "Content-Length: 5\r\nExpect: 100-continue\r\n\r\n"), TestCt);
        Assert.AreEqual("HTTP/1.1 100 Continue\r\n\r\n", await ReadHead(stream));

        await stream.WriteAsync("hello"u8.ToArray(), TestCt);
        var head = await ReadHead(stream);
        StringAssert.StartsWith(head, "HTTP/1.1 200 OK\r\n");
        Assert.AreEqual("{\"bytes\":5}", Encoding.ASCII.GetString(await ReadBody(stream, head)));
    }

    // a request that names the key is told what is wrong, for a person with curl, and its connection ends once the body
    // it carries has come, as a close before it may reach the sender as a reset that loses the reply
    [TestMethod]
    [DataRow("GET /speedtest/{0}/nothing HTTP/1.1", "404 Not Found", "")]
    [DataRow("POST /speedtest/{0}/ping HTTP/1.1\r\nContent-Length: 3", "405 Method Not Allowed", "abc")]
    [DataRow("GET /speedtest/{0}/upload HTTP/1.1", "405 Method Not Allowed", "")]
    [DataRow("GET /speedtest/{0}/download?bytes=1e9 HTTP/1.1", "400 Bad Request", "")]
    [DataRow("GET /speedtest/{0}/download?bytes=1000000001 HTTP/1.1", "400 Bad Request", "")]
    [DataRow("POST /speedtest/{0}/upload HTTP/1.1\r\nTransfer-Encoding: chunked", "411 Length Required",
        "3\r\nabc\r\n0\r\n\r\n")]
    [DataRow("POST /speedtest/{0}/upload HTTP/1.1\r\nContent-Length: 1000000001", "413 Payload Too Large", "")]
    public async Task A_wrong_request_under_the_key_is_told_why_and_closed(string request, string status,
        string body)
    {
        await using var server = await CreateServer(Key);
        using var tcpClient = new TcpClient();
        await using var stream = await Connect(server, tcpClient);

        await stream.WriteAsync(Encoding.ASCII.GetBytes(string.Format(request, Key) + "\r\nHost: x\r\n\r\n" + body),
            TestCt);
        var head = await ReadHead(stream);
        StringAssert.StartsWith(head, $"HTTP/1.1 {status}\r\n");
        StringAssert.Contains(head, "\r\nConnection: close\r\n");
        await ReadBody(stream, head);
        Assert.AreEqual(0, await stream.ReadAsync(new byte[1], TestCt), "The connection stayed.");
    }

    // the testers of a shared key share a bounded part of the server, which tells the rest to come back later, and a
    // transfer's end frees its part
    [TestMethod]
    public async Task Transfers_past_the_servers_bound_are_told_to_wait()
    {
        await using var server = await CreateServer(Key);
        var connections = new List<(TcpClient Client, SslStream Stream)>();
        try {
            for (var i = 0; i < 16; i++) {
                var tcpClient = new TcpClient();
                var stream = await Connect(server, tcpClient);
                connections.Add((tcpClient, stream));
                await stream.WriteAsync(Encoding.ASCII.GetBytes(
                    $"GET /speedtest/{Key}/download?bytes=1000000000 HTTP/1.1\r\nHost: x\r\n\r\n"), TestCt);
                StringAssert.StartsWith(await ReadHead(stream), "HTTP/1.1 200 OK\r\n");
            }

            using var busyClient = new TcpClient();
            await using var busyStream = await Connect(server, busyClient);
            await busyStream.WriteAsync(Encoding.ASCII.GetBytes(
                $"GET /speedtest/{Key}/download?bytes=1 HTTP/1.1\r\nHost: x\r\n\r\n"), TestCt);
            var busyHead = await ReadHead(busyStream);
            StringAssert.StartsWith(busyHead, "HTTP/1.1 503 Service Unavailable\r\n");
            StringAssert.Contains(busyHead, "\r\nRetry-After: 60\r\n");
        }
        finally {
            foreach (var connection in connections) {
                await connection.Stream.DisposeAsync();
                connection.Client.Dispose();
            }
        }

        // the closed ones' parts come free as the server's writes to them fail
        await VhTestUtil.AssertEqualsWait(true, async () => {
            using var tcpClient = new TcpClient();
            await using var stream = await Connect(server, tcpClient);
            await stream.WriteAsync(Encoding.ASCII.GetBytes(
                $"GET /speedtest/{Key}/download?bytes=1 HTTP/1.1\r\nHost: x\r\n\r\n"), TestCt);
            return (await ReadHead(stream)).StartsWith("HTTP/1.1 200 OK\r\n", StringComparison.Ordinal);
        }, cancellationToken: TestCt);
    }

    // The request line, which holds the key, went to the request log at Debug, and a shared log would give the key away
    [TestMethod]
    [DoNotParallelize] // sets the process's log level
    public async Task The_log_never_holds_the_key()
    {
        var key = "Key_" + Guid.NewGuid().ToString("N");
        var logCapture = TestLogCapture.Instance;
        logCapture.CaptureLines(key);
        var minLogLevel = VhLogger.MinLogLevel;
        try {
            VhLogger.MinLogLevel = LogLevel.Trace;
            await using var server = await CreateServer(key);
            using var tcpClient = new TcpClient();
            await using var stream = await Connect(server, tcpClient);
            await Exchange(stream, $"GET /speedtest/{key}/ HTTP/1.1\r\nHost: x\r\n\r\n");
            await Exchange(stream, $"GET /speedtest/{key}/ping HTTP/1.1\r\nHost: x\r\n\r\n");
            await Exchange(stream, $"GET /speedtest/{key}/download?bytes=10 HTTP/1.1\r\nHost: x\r\n\r\n");
            await Exchange(stream, $"POST /speedtest/{key}/upload HTTP/1.1\r\nHost: x\r\nContent-Length: 10\r\n\r\n",
                new byte[10]);

            // a key this server doesn't take may be another's, or its own of before
            await Exchange(stream, $"GET /speedtest/{key}-old/ HTTP/1.1\r\nHost: x\r\n\r\n");
            await Exchange(stream, $"GET /speedtest/{key}/nothing HTTP/1.1\r\nHost: x\r\n\r\n");
        }
        finally {
            VhLogger.MinLogLevel = minLogLevel;
        }

        Assert.IsEmpty(logCapture.GetLines(key), string.Join(Environment.NewLine, logCapture.GetLines(key)));
    }

    // an app holds its server's secret in its access key, so it can run the speed test to diagnose its connection
    // with nothing more (owner, 2026-12-14: "let speedtest work with farmkey too ... let client do some diagnose")
    [TestMethod]
    [DataRow(true)]
    [DataRow(false)]
    public async Task The_key_an_access_key_gives_opens_it_while_it_is_on(bool isOn)
    {
        await using var server = await CreateServer(isOn ? Key : null);
        var token = await TestHelper.CreateAccessToken(server);
        var appKey = SpeedTestKeys.FromServerSecret(token.ServerToken.Secret ??
                                                    throw new InvalidOperationException("The token has no secret."));
        using var tcpClient = new TcpClient();
        await using var stream = await Connect(server, tcpClient);

        var ping = await Exchange(stream, $"GET /speedtest/{appKey}/ping HTTP/1.1\r\nHost: x\r\n\r\n");
        StringAssert.StartsWith(ping.Head, isOn ? "HTTP/1.1 200 OK\r\n" : "HTTP/1.1 401 Unauthorized\r\n");
    }

    // a new key ends the transfers the old one let in, so replacing a shared key ends its use at once; the same key
    // given again ends nothing
    [TestMethod]
    public async Task A_new_key_ends_the_transfers_of_the_old()
    {
        var service = new SpeedTestService();
        service.Configure(Key, ServerSecret);
        await using var stream = new HttpReadStream(new SlowSinkStream(Encoding.ASCII.GetBytes(
            $"GET /speedtest/{Key}/download?bytes=1000000000 HTTP/1.1\r\nHost: x\r\n\r\n")));
        var request = await WebFront.ReadRequest(stream, TestCt) ??
                      throw new AssertFailedException("The request was refused.");

        var serve = service.TryServe(stream, request, IPEndPoint.Parse("127.0.0.1:1"), TestCt);
        service.Configure(Key, ServerSecret);
        await Task.Delay(300, TestCt);
        Assert.IsFalse(serve.IsCompleted, "The same key ended the download.");

        service.Configure("Another-key-0123456789", ServerSecret);
        Assert.AreEqual(WebFrontNext.Close, await serve.WaitAsync(TimeSpan.FromSeconds(5), TestCt));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void The_configuration_report_hides_the_key(bool isAnonymous)
    {
        var report = VpnHoodServer.GetServerConfigReport(new ServerConfig { SpeedTestKey = Key }, isAnonymous);
        Assert.DoesNotContain(Key, report);
    }

    private async Task<VpnHoodServer> CreateServer(string? speedTestKey)
    {
        var options = TestHelper.CreateFileAccessManagerOptions();
        options.SpeedTestKey = speedTestKey;
        return await TestHelper.CreateServer(options);
    }

    private async Task<SslStream> Connect(VpnHoodServer server, TcpClient tcpClient)
    {
        var token = await TestHelper.CreateAccessToken(server);
        var endPoint = token.ServerToken.HostEndPoints?.First() ??
                       throw new InvalidOperationException("The token has no endpoint.");
        await tcpClient.ConnectAsync(endPoint, TestCt);
        var stream = new SslStream(tcpClient.GetStream());
        await stream.AuthenticateAsClientAsync(new SslClientAuthenticationOptions {
            TargetHost = token.ServerToken.HostName,
            RemoteCertificateValidationCallback = (_, _, _, _) => true
        }, TestCt);

        return stream;
    }

    private async Task<(string Head, byte[] Body)> Exchange(Stream stream, string head, byte[]? body = null)
    {
        await stream.WriteAsync(Encoding.ASCII.GetBytes(head), TestCt);
        if (body != null)
            await stream.WriteAsync(body, TestCt);

        var replyHead = await ReadHead(stream);
        return (replyHead, await ReadBody(stream, replyHead));
    }

    private async Task<string> ReadHead(Stream stream)
    {
        var head = new StringBuilder();
        var buffer = new byte[1];
        while (!head.ToString().EndsWith("\r\n\r\n", StringComparison.Ordinal)) {
            if (await stream.ReadAsync(buffer, TestCt) == 0)
                throw new EndOfStreamException("The connection closed before the reply's end.");

            head.Append((char)buffer[0]);
        }

        return head.ToString();
    }

    private async Task<byte[]> ReadBody(Stream stream, string head)
    {
        var body = new byte[long.Parse(Regex.Match(head, "Content-Length: (\\d+)").Groups[1].Value)];
        await stream.ReadExactlyAsync(body, TestCt);
        return body;
    }

    private static async Task<byte[]> Decompress(byte[] body)
    {
        await using var gzipStream = new GZipStream(new MemoryStream(body), CompressionMode.Decompress);
        using var memoryStream = new MemoryStream();
        await gzipStream.CopyToAsync(memoryStream);
        return memoryStream.ToArray();
    }

    private static string[] GetValues(string word) =>
        Regex.Matches(word, "\\{\\w+\\}").Select(x => x.Value).ToArray();

    private static string WithoutDate(string reply) =>
        Regex.Replace(reply, "\r\nDate: [^\r]*\r\n", "\r\nDate: *\r\n");

    // a request to read, and a reader that takes each write a millisecond late, so a long download goes on for a while
    private sealed class SlowSinkStream(byte[] input) : Stream
    {
        private readonly MemoryStream _input = new(input);

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();

        public override long Position {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            _input.ReadAsync(buffer, cancellationToken);

        public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default) => await Task.Delay(1, cancellationToken);

        public override Task FlushAsync(CancellationToken cancellationToken) => Task.CompletedTask;
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
