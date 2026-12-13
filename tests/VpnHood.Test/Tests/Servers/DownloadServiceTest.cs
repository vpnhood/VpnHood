using System.Net;
using System.Text;
using VpnHood.Core.Server;
using VpnHood.Core.Server.ProbeResistance;
using VpnHood.Test.Providers;

namespace VpnHood.Test.Tests.Servers;

[TestClass]
public class DownloadServiceTest : TestBase
{
    // The folder was checked as a bare prefix of the file's full path, so a request could climb into a sibling folder
    // whose name begins with the folder's
    [TestMethod]
    public void A_download_stays_inside_its_folder()
    {
        var downloadsPath = Path.Combine(TestHelper.WorkingPath, "downloads");
        var privatePath = Path.Combine(TestHelper.WorkingPath, "downloads-private");
        Directory.CreateDirectory(downloadsPath);
        Directory.CreateDirectory(privatePath);
        File.WriteAllText(Path.Combine(downloadsPath, "file.txt"), "public");
        File.WriteAllText(Path.Combine(privatePath, "secret.txt"), "secret");

        Assert.IsNotNull(DownloadService.ResolveFilePath(downloadsPath, "/downloads/file.txt", out _, out _));
        Assert.IsNull(DownloadService.ResolveFilePath(downloadsPath, "/downloads/../downloads-private/secret.txt",
            out _, out _));
    }

    // The path was not decoded, so a file whose name the URL escapes, such as one with a space, was never found; it is
    // decoded before the folder check, so an escaped climb stays outside too
    [TestMethod]
    public void A_download_whose_name_the_url_escapes_is_found()
    {
        var downloadsPath = Path.Combine(TestHelper.WorkingPath, "downloads");
        var privatePath = Path.Combine(TestHelper.WorkingPath, "downloads-private");
        Directory.CreateDirectory(downloadsPath);
        Directory.CreateDirectory(privatePath);
        File.WriteAllText(Path.Combine(downloadsPath, "my file.txt"), "public");
        File.WriteAllText(Path.Combine(privatePath, "secret.txt"), "secret");

        Assert.IsNotNull(DownloadService.ResolveFilePath(downloadsPath, "/downloads/my%20file.txt", out _, out _));
        Assert.IsNull(DownloadService.ResolveFilePath(downloadsPath, "/downloads/..%2Fdownloads-private%2Fsecret.txt",
            out _, out _));
        Assert.IsNull(DownloadService.ResolveFilePath(downloadsPath, "/downloads/my%00file.txt", out _, out _));
    }

    // a name beyond ASCII went in the encoded form alone, which Safari shows as it is. As ASP.NET Core writes it: the
    // ASCII name with '_' for the rest, and the UTF-8 form
    [TestMethod]
    public async Task A_download_reply_names_the_file_in_utf8_too()
    {
        var request = await ReadRequest("GET /downloads/x HTTP/1.1\r\nHost: x");
        var reply = Encoding.ASCII.GetString(WebReplies.Download(request, 10, "application/octet-stream", "файл.txt"));

        StringAssert.Contains(reply,
            "Content-Disposition: attachment; filename=____.txt; filename*=UTF-8''%D1%84%D0%B0%D0%B9%D0%BB.txt\r\n");
    }

    // .NET's header type refused a name with a double quote, which a Linux file may have, so the download failed; and its
    // form was not ASP.NET Core's (utf-8'' in lower case, an RFC 2047 copy), a tell to a probe that knows the name
    [TestMethod]
    [DataRow("report.pdf", "attachment; filename=report.pdf; filename*=UTF-8''report.pdf")]
    [DataRow("my file.txt", "attachment; filename=\"my file.txt\"; filename*=UTF-8''my%20file.txt")]
    [DataRow("say \"hi\".txt", "attachment; filename=\"say \\\"hi\\\".txt\"; filename*=UTF-8''say%20%22hi%22.txt")]
    public async Task A_download_reply_names_the_file_as_aspnet_core_does(string fileName, string expected)
    {
        var request = await ReadRequest("GET /downloads/x HTTP/1.1\r\nHost: x");
        Assert.AreEqual(expected, AspNetContentDisposition.Attachment(fileName));
        StringAssert.Contains(Encoding.ASCII.GetString(WebReplies.Download(request, 10, "text/plain", fileName)),
            $"Content-Disposition: {expected}\r\n");
    }

    // Every download said Connection: close, which Kestrel says only where the request asks: a probe's tell
    [TestMethod]
    [DataRow("GET /downloads/x HTTP/1.1\r\nHost: x", null)]
    [DataRow("GET /downloads/x HTTP/1.1\r\nHost: x\r\nConnection: close", "close")]
    [DataRow("GET /downloads/x HTTP/1.0", "close")]
    [DataRow("GET /downloads/x HTTP/1.0\r\nConnection: keep-alive", "keep-alive")]
    public async Task A_download_reply_names_its_connection_only_where_the_request_asks(string head,
        string? connection)
    {
        var request = await ReadRequest(head);
        var reply = Encoding.ASCII.GetString(WebReplies.Download(request, 10, "text/plain", "x"));

        var connectionLine = connection != null ? $"Connection: {connection}\r\n" : "";
        StringAssert.StartsWith(reply,
            $"HTTP/1.1 200 OK\r\nContent-Length: 10\r\n{connectionLine}Content-Type: text/plain\r\n");
    }

    // The head went in a write of its own and the body in another, so in TLS records of their own, where Kestrel sends
    // a small file in one with its head: a probe's tell
    [TestMethod]
    public async Task A_small_download_goes_out_with_its_head_in_one_write()
    {
        var downloadsPath = Path.Combine(TestHelper.WorkingPath, "downloads");
        Directory.CreateDirectory(downloadsPath);
        await File.WriteAllTextAsync(Path.Combine(downloadsPath, "small.txt"), "VpnHood download.", TestCt);

        await using var source =
            new WriteRecordingStream("GET /downloads/small.txt HTTP/1.1\r\nHost: x\r\n\r\n"u8.ToArray());

        await using var stream = new HttpReadStream(source);
        var request = await WebFront.ReadRequest(stream, TestCt) ??
                      throw new AssertFailedException("The request was refused.");

        await new DownloadService(downloadsPath).TryServeDownload(stream, request, IPEndPoint.Parse("127.0.0.1:1"),
            TestCt);

        var reply = Encoding.ASCII.GetString(Assert.ContainsSingle(source.Writes).Span);
        StringAssert.StartsWith(reply, "HTTP/1.1 200 OK\r\n");
        StringAssert.EndsWith(reply, "\r\n\r\nVpnHood download.");
    }

    // A reader that stopped reading held the download's write, and the file with it, for as long as the connection
    // lasted: each write is bounded as the web front's replies are, and the file is free once the download ends
    [TestMethod]
    public async Task A_stalled_download_ends_in_bounded_time_and_frees_its_file()
    {
        var filePath = await CreateDownload("stalled.txt");
        await using var source = new HeldStream("GET /downloads/stalled.txt HTTP/1.1\r\nHost: x\r\n\r\n"u8.ToArray(),
            isWriteHeld: true);

        await using var stream = new HttpReadStream(source);
        var request = await WebFront.ReadRequest(stream, TestCt) ??
                      throw new AssertFailedException("The request was refused.");

        // 5 s and a second at most for a reply this short, as Kestrel's least rate is 240 bytes a second
        var next = await new DownloadService(Path.GetDirectoryName(filePath))
            .TryServeDownload(stream, request, IPEndPoint.Parse("127.0.0.1:1"), TestCt)
            .WaitAsync(TimeSpan.FromSeconds(15), TestCt);

        Assert.AreEqual(WebFrontNext.Reset, next);
        await using var exclusive = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    // The file stayed open until the request's body, which the reply did not need, was drained, which may take
    // Kestrel's drain timeout: it is closed once the download is out
    [TestMethod]
    public async Task A_download_frees_its_file_before_the_request_body_drains()
    {
        var filePath = await CreateDownload("drained.txt");
        await using var source = new HeldStream(
            "GET /downloads/drained.txt HTTP/1.1\r\nHost: x\r\nContent-Length: 10\r\n\r\n"u8.ToArray(),
            isWriteHeld: false);

        await using var stream = new HttpReadStream(source);
        var request = await WebFront.ReadRequest(stream, TestCt) ??
                      throw new AssertFailedException("The request was refused.");

        var serve = new DownloadService(Path.GetDirectoryName(filePath))
            .TryServeDownload(stream, request, IPEndPoint.Parse("127.0.0.1:1"), TestCt);

        try {
            // the download is out, and the drain waits at its read for the body the peer holds back
            await source.ReadHeld.WaitAsync(TimeSpan.FromSeconds(10), TestCt);
            Assert.AreEqual(1, source.WriteCount);
            Assert.IsFalse(serve.IsCompleted);
            await using var exclusive = new FileStream(filePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        }
        finally {
            source.ReleaseReads();
        }

        Assert.AreEqual(WebFrontNext.Close, await serve.WaitAsync(TimeSpan.FromSeconds(10), TestCt));
    }

    private async Task<string> CreateDownload(string fileName)
    {
        var downloadsPath = Path.Combine(TestHelper.WorkingPath, "downloads_" + Guid.CreateVersion7());
        Directory.CreateDirectory(downloadsPath);
        var filePath = Path.Combine(downloadsPath, fileName);
        await File.WriteAllTextAsync(filePath, "VpnHood download.", TestCt);
        return filePath;
    }

    private async Task<HttpRequestHead> ReadRequest(string head)
    {
        await using var stream = new HttpReadStream(new MemoryStream(Encoding.ASCII.GetBytes($"{head}\r\n\r\n")));
        return await WebFront.ReadRequest(stream, TestCt) ??
               throw new AssertFailedException("The request was refused.");
    }
}
