using Microsoft.Net.Http.Headers;
using VpnHood.Core.Server.ProbeResistance;

namespace VpnHood.Test.KestrelParity;

// A download's Content-Disposition, ours and ASP.NET Core's for a file result's download name, as a probe that knows a
// file's name compares them
[TestClass]
public class ContentDispositionParityTest
{
    [TestMethod]
    [DataRow("report.pdf")]
    [DataRow("my file.txt")]
    [DataRow("say \"hi\".txt")]
    [DataRow("\"quoted\"")]
    [DataRow("back\\slash.txt")]
    [DataRow("a;b=c,d (1).txt")]
    [DataRow("percent%*'.txt")]
    [DataRow("файл.txt")]
    [DataRow("名前.zip")]
    [DataRow("smile😀.txt")]
    public void A_downloads_name_is_written_as_aspnet_core_writes_it(string fileName)
    {
        var aspNetCore = new ContentDispositionHeaderValue("attachment");
        aspNetCore.SetHttpFileName(fileName);

        Assert.AreEqual(aspNetCore.ToString(), AspNetContentDisposition.Attachment(fileName));
    }
}
