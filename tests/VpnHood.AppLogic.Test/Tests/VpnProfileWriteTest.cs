using System.Net;
using VpnHood.AppLogic.Api.VpnProfiles;
using VpnHood.AppLogic.App.VpnProfiles;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.Core.Common.Tokens;
using VpnHood.Net.Toolkit.Storages;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.Test.Tests;

// The profiles' writes, as a full disk or a refused write fails them
[TestClass]
public class VpnProfileWriteTest : TestAppBase
{
    // A change was made in memory before its write, which left it there where the write failed: the person saw it
    // until a restart lost it. The profiles go back to their last written state, and the caller hears of the failure
    [TestMethod]
    public async Task A_change_that_could_not_be_written_is_undone()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var storageProvider = new WriteRefusingStorageProvider { IsRefusing = false };
        var storage = new Storage(storageProvider, Path.Combine(TestAppHelper.WorkingPath, Guid.NewGuid().ToString()));
        var profileService = new VpnProfileService(storage, app.Descriptor, authenticationProvider: null);
        var profile = profileService.ImportAccessKey(CreateToken().ToAccessKey());

        storageProvider.IsRefusing = true;
        Assert.ThrowsExactly<IOException>(() => profileService.Update(profile.VpnProfileId,
            new VpnProfileUpdateParams { VpnProfileName = new Patch<string?>("renamed") }));
        Assert.AreNotEqual("renamed", profileService.FindById(profile.VpnProfileId)?.VpnProfileName);

        Assert.ThrowsExactly<IOException>(() => profileService.Delete(profile.VpnProfileId));
        Assert.IsNotNull(profileService.FindById(profile.VpnProfileId));

        // the next write, of another change, carries neither refused one
        storageProvider.IsRefusing = false;
        profileService.ImportAccessKey(CreateToken().ToAccessKey());
        var savedProfile = new VpnProfileService(storage, app.Descriptor, authenticationProvider: null)
            .FindById(profile.VpnProfileId);

        Assert.IsNotNull(savedProfile, "The refused delete was written with the next change.");
        Assert.AreNotEqual("renamed", savedProfile.VpnProfileName, "The refused rename was written with the next change.");
    }

    private static Token CreateToken()
    {
        var randomId = Guid.NewGuid();
        return new Token {
            Name = "Test Server",
            IssuedAt = DateTime.UtcNow,
            SupportId = "1",
            TokenId = randomId.ToString(),
            Secret = randomId.ToByteArray(),
            ServerToken = new ServerToken {
                HostEndPoints = [IPEndPoint.Parse("127.0.0.1:443")],
                CertificateHash = randomId.ToByteArray(),
                HostName = randomId.ToString(),
                HostPort = 443,
                Secret = randomId.ToByteArray(),
                CreatedTime = DateTime.UtcNow,
                IsValidHostName = false
            }
        };
    }
}
