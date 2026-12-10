using System.Text;
using VpnHood.Core.Server;
using VpnHood.Core.Server.ProbeResistance;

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
    public void A_download_reply_names_the_file_in_utf8_too()
    {
        var reply = Encoding.ASCII.GetString(WebReplies.Download(10, "application/octet-stream", "файл.txt"));

        StringAssert.Contains(reply,
            "Content-Disposition: attachment; filename=____.txt; filename*=UTF-8''%D1%84%D0%B0%D0%B9%D0%BB.txt\r\n");
    }

    // .NET's header type refused a name with a double quote, which a Linux file may have, so the download failed; and its
    // form was not ASP.NET Core's (utf-8'' in lower case, an RFC 2047 copy), a tell to a probe that knows the name
    [TestMethod]
    [DataRow("report.pdf", "attachment; filename=report.pdf; filename*=UTF-8''report.pdf")]
    [DataRow("my file.txt", "attachment; filename=\"my file.txt\"; filename*=UTF-8''my%20file.txt")]
    [DataRow("say \"hi\".txt", "attachment; filename=\"say \\\"hi\\\".txt\"; filename*=UTF-8''say%20%22hi%22.txt")]
    public void A_download_reply_names_the_file_as_aspnet_core_does(string fileName, string expected)
    {
        Assert.AreEqual(expected, AspNetContentDisposition.Attachment(fileName));
        StringAssert.Contains(Encoding.ASCII.GetString(WebReplies.Download(10, "text/plain", fileName)),
            $"Content-Disposition: {expected}\r\n");
    }
}
