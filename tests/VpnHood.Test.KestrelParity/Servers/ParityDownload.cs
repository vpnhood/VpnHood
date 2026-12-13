namespace VpnHood.Test.KestrelParity.Servers;

// The one small file both servers serve for the download probes: our server from its downloads folder, the reference
// from an anonymous endpoint, so their replies compare whole, the body included
internal static class ParityDownload
{
    public const string FileName = "parity.txt";
    public const string Path = "/downloads/" + FileName;
    public const string ContentType = "text/plain";
    public static byte[] Content => "VpnHood parity download.\n"u8.ToArray();
}
