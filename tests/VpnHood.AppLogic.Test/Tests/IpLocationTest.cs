using System.IO.Compression;
using System.Net;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Assets;
using VpnHood.Net.Toolkit.Streams;
using VpnHood.Net.IpLocations.Providers.Offlines;
using VpnHood.Net.IpLocations.Providers.SqliteProvider;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.Test.Tests;

[TestClass]
public class IpLocationTest : TestAppBase
{
    [TestMethod]
    public async Task CheckSqliteFromLocationFile()
    {
        var sqliteConnectionString = new SqliteConnectionStringBuilder {
            DataSource = "file:IpLocations?mode=memory&cache=shared",
            Mode = SqliteOpenMode.Memory,
            Cache = SqliteCacheMode.Shared
        }.ToString();

        await using var keepAliveConnection = new SqliteConnection(sqliteConnectionString);
        await keepAliveConnection.OpenAsync(TestCt);

        var ipLocationAsset = new Asset(TestAppHelper.AssetProvider, TestAppHelper.IpLocationAssetPath);
        await IpLocationSqliteBuilder.Build(ipLocationAsset, keepAliveConnection, TestCt);

        await using var ipLocationSqliteProvider =
            await IpLocationSqliteProvider.Open(keepAliveConnection, leaveOpen: true);
        using var localRangeProvider = new LocalIpRangeLocationProvider(
            ipLocationAsset,
            () => null);

        // compare ip ranges for a country
        var sqliteRanges = await ipLocationSqliteProvider.GetIpRanges("TR", TestCt);
        var localRanges = await localRangeProvider.GetIpRanges("TR", TestCt);
        Assert.IsTrue(sqliteRanges.SequenceEqual(localRanges), "SQLite ranges differ from local ranges for TR.");

        // get country by ip using provider
        var ipToCheck = IPAddress.Parse("75.63.95.93");
        var sqliteLocation = await ipLocationSqliteProvider.GetLocation(ipToCheck, TestCt);
        var localLocation = await localRangeProvider.GetLocation(ipToCheck, TestCt);
        Assert.AreEqual(sqliteLocation.CountryCode, localLocation.CountryCode,
            "Country code mismatch between providers.");

        // verify ip is in country ranges
        var sqliteCountryRanges = await ipLocationSqliteProvider.GetIpRanges(sqliteLocation.CountryCode, TestCt);
        Assert.IsTrue(sqliteCountryRanges.Any(x => x.IsInRange(ipToCheck)),
            "SQLite provider ranges do not contain test IP.");
    }

    private async Task UpdateIp2LocationFile()
    {
        // update current ipLocation in app project after a week
        var vhFolder = TestHelper.GetParentDirectory(Directory.GetCurrentDirectory(), 6);
        var solutionFolder = Path.Combine(vhFolder, "VpnHood.Net.IpLocations.Assets.Ip2LocationLite");
        var projectFolder = Path.Combine(solutionFolder, "VpnHood.Net.IpLocations.Assets.Ip2LocationLite");
        var ipLocationFile = Path.Combine(projectFolder, "Resources", "IpLocations.zip");
        VhLogger.Instance.LogInformation("ipLocationFile: {ipLocationFile}", ipLocationFile);
        // the project and its token sit beside the main checkout only, not beside a worktree or CI's
        if (!Directory.Exists(projectFolder))
            Assert.Inconclusive($"The Ip2Location project is not beside this checkout: {projectFolder}");

        // find token (stored as its own secret file under .user/vendors, see pub/lib secret layout)
        var userSecretFile = Path.Combine(vhFolder, ".user", "vendors", "ip2location", "ip2location_token.txt");
        if (!File.Exists(userSecretFile))
            Assert.Inconclusive($"The Ip2Location token is not beside this checkout: {userSecretFile}");

        var ip2LocationToken = (await File.ReadAllTextAsync(userSecretFile, TestCt)).Trim();
        ArgumentException.ThrowIfNullOrWhiteSpace(ip2LocationToken);

        if (File.GetLastWriteTimeUtc(ipLocationFile) > DateTime.UtcNow - TimeSpan.FromDays(7))
            return;

        // one download for the data and IP2Location's own notice and license file, which travel with it
        await using var zipArchive = await DownloadIp2LocationLite(ip2LocationToken);
        var licensesFolder = Path.Combine(projectFolder, "Licenses");
        var noticeFile = await ExtractIp2LocationNotice(zipArchive, licensesFolder);
        var licenseFile = Path.Combine(licensesFolder, "LICENSE-CC-BY-SA-4.0.TXT");
        await GetRequiredEntry(zipArchive, "LICENSE-CC-BY-SA-4.0.TXT")
            .ExtractToFileAsync(licenseFile, overwrite: true, TestCt);

        await using var csvStream = await GetRequiredEntry(zipArchive, "IP2LOCATION-LITE-DB1.IPV6.CSV").OpenAsync(TestCt);
        await Ip2LocationDbParser.BuildLocalIpRangeLocationDb(csvStream, ipLocationFile, TestCt);

        // commit these three alone and sync: the push publishes the package, so no other edit in that repo may ride along
        try {
            var gitBase = $"--git-dir=\"{solutionFolder}/.git\" --work-tree=\"{solutionFolder}\"";
            var paths = $"\"{ipLocationFile}\" \"{noticeFile}\" \"{licenseFile}\"";
            await OsUtils.ExecuteCommandAsync("git", $"{gitBase} commit -m Publish -- {paths}", TestCt);
            await OsUtils.ExecuteCommandAsync("git", $"{gitBase} pull", TestCt);
            await OsUtils.ExecuteCommandAsync("git", $"{gitBase} push", TestCt);
        }
        catch (ExternalException ex) when (ex.ErrorCode == 1) {
            VhLogger.Instance.LogInformation("Nothing has been updated.");
        }
    }

    private async Task<ZipArchive> DownloadIp2LocationLite(string token)
    {
        // ReSharper disable once ShortLivedHttpClient
        using var httpClient = new HttpClient();
        // ReSharper disable once StringLiteralTypo
        var url = $"https://www.ip2location.com/download/?token={token}&file=DB1LITECSVIPV6";
        await using var netStream = await httpClient.GetStreamAsync(url, TestCt);
        var zipStream = new MemoryStream();
        await netStream.CopyToAsync(zipStream, TestCt);
        zipStream.Position = 0;
        return new ZipArchive(zipStream, ZipArchiveMode.Read);
    }

    // IP2Location may move DB1 to other terms (its notice says so): stop before any data under them is published
    private async Task<string> ExtractIp2LocationNotice(ZipArchive zipArchive, string licensesFolder)
    {
        var entry = GetRequiredEntry(zipArchive, "README_LITE.TXT");
        await using var stream = await entry.OpenAsync(TestCt);
        using var reader = new StreamReader(stream);
        var notice = Regex.Replace(await reader.ReadToEndAsync(TestCt), @"\s+", " ");
        if (!notice.Contains("This database is licensed under the Creative Commons Attribution-ShareAlike 4.0 International License"))
            Assert.Fail("IP2Location's README_LITE.TXT no longer puts DB1 under CC BY-SA 4.0. Read its terms before publishing this data.");

        var noticeFile = Path.Combine(licensesFolder, entry.Name);
        await entry.ExtractToFileAsync(noticeFile, overwrite: true, TestCt);
        return noticeFile;
    }

    private static ZipArchiveEntry GetRequiredEntry(ZipArchive zipArchive, string name)
    {
        return zipArchive.GetEntry(name) ??
               throw new InvalidOperationException($"IP2Location's download has no {name}.");
    }

    [TestMethod]
    public async Task IpLocations_must_be_loaded()
    {
        await UpdateIp2LocationFile();

        var appOptions = TestAppHelper.CreateAppOptions();
        await using var app = TestAppHelper.CreateClientApp(appOptions: appOptions);
        Assert.IsNotNull(app.IpRangeLocationProvider);
        var countryCodes = await app.IpRangeLocationProvider.GetCountryCodes(TestCt);
        Assert.IsTrue(countryCodes.Any(x => x == "US"),
            "Countries has not been extracted.");

        // a country whose name holds a comma in IP2Location's CSV: a database built by a parser that splits at
        // every comma leaves it out
        Assert.IsTrue(countryCodes.Contains("TZ"), "The shipped database has no Tanzania.");

        // make sure GetIpRange works
        Assert.IsTrue((await app.IpRangeLocationProvider.GetIpRanges("US", TestCt)).Any());
        Assert.IsTrue((await app.IpRangeLocationProvider.GetIpRanges("TZ", TestCt)).Any());
    }
}