using System.Text.Json.Nodes;
using VpnHood.AppLogic.Api.Settings;
using VpnHood.AppLogic.App.Settings;
using VpnHood.AppLogic.App.VpnProfiles;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.Net.Toolkit.Storages;

namespace VpnHood.AppLogic.Test.Tests;

// The migrations of an older version's settings and profiles, where their write fails, as on a full disk. Each wrote
// the file on its own, and where its write failed, the load read the old keys, which failed it or were lost on it. The
// storage refuses the write, and the file is read-only too, as the migrations before wrote it around the storage.
[TestClass]
public class MigrationWriteTest : TestAppBase
{
    // the settings as an older version wrote them, each key a migration turns: every setting went back to its default
    [TestMethod]
    public async Task Settings_whose_migrations_could_not_be_written_still_load()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var vpnProfile = app.VpnProfileService.ImportAccessKey(TestAppHelper.CreateOfflineToken().ToAccessKey());
        app.UserSettings.DropUdp = true;
        app.UserSettings.VpnProfileId = vpnProfile.VpnProfileId;
        app.SettingsService.Save();
        await app.DisposeAsync();

        var filePath = Path.Combine(app.StorageFolderPath, "settings.json");
        var root = JsonNode.Parse(await File.ReadAllTextAsync(filePath, TestCt)) ??
                   throw new InvalidDataException("No settings.");
        var userSettings = root["UserSettings"]?.AsObject() ?? throw new InvalidDataException("No user settings.");
        userSettings["KillSwitch"] = true;
        userSettings["KillSwitchLockdown"] = true;
        userSettings["ProxySettings"] = new JsonObject { ["Mode"] = "Device" };
        userSettings.Remove("UseTcpForwarding");
        userSettings["UseTcpProxy"] = true;
        userSettings.Remove("VpnProfileId");
        userSettings["ClientProfileId"] = vpnProfile.VpnProfileId.ToString();
        var oldText = root.ToJsonString();
        await File.WriteAllTextAsync(filePath, oldText, TestCt);

        File.SetAttributes(filePath, FileAttributes.ReadOnly);
        try {
            var settingsService = new AppSettingsService(
                new Storage(new WriteRefusingStorageProvider(), app.StorageFolderPath), remoteSettingsUrl: null);
            var loaded = settingsService.Settings.UserSettings;
            Assert.IsTrue(loaded.DropUdp, "The settings went back to their defaults.");
            Assert.AreEqual(KillSwitchMode.Lockdown, loaded.KillSwitch);
            Assert.AreEqual(AppProxyMode.NoProxy, loaded.ProxySettings.Mode);
            Assert.IsTrue(loaded.UseTcpForwarding);
            Assert.AreEqual(vpnProfile.VpnProfileId, loaded.VpnProfileId);
            Assert.AreEqual(oldText, await File.ReadAllTextAsync(filePath, TestCt), "The migrations' write was not refused.");
        }
        finally {
            File.SetAttributes(filePath, FileAttributes.Normal);
        }
    }

    // The profiles as the releases before the rename wrote them: none loaded, and the next save wrote the built-in keys
    // over the person's
    [TestMethod]
    public async Task Profiles_whose_migration_could_not_be_written_still_load()
    {
        await using var app = TestAppHelper.CreateClientApp();
        var vpnProfile = app.VpnProfileService.ImportAccessKey(TestAppHelper.CreateOfflineToken().ToAccessKey());
        await app.DisposeAsync();

        var folderPath = Path.Combine(app.StorageFolderPath, "profiles");
        var filePath = Path.Combine(folderPath, "vpn_profiles.json");
        var oldText = (await File.ReadAllTextAsync(filePath, TestCt))
            .Replace("\"VpnProfileId\"", "\"ClientProfileId\"")
            .Replace("\"VpnProfileName\"", "\"ClientProfileName\"");
        await File.WriteAllTextAsync(filePath, oldText, TestCt);

        var storageProvider = new WriteRefusingStorageProvider();
        File.SetAttributes(filePath, FileAttributes.ReadOnly);
        VpnProfileService profileService;
        try {
            profileService = new VpnProfileService(new Storage(storageProvider, folderPath), app.Descriptor,
                authenticationProvider: null);

            Assert.IsNotNull(profileService.FindById(vpnProfile.VpnProfileId), "The person's profile was lost.");
            Assert.AreEqual(oldText, await File.ReadAllTextAsync(filePath, TestCt), "The migration's write was not refused.");
        }
        finally {
            File.SetAttributes(filePath, FileAttributes.Normal);
        }

        // the next save, of another change, writes the person's profile
        storageProvider.IsRefusing = false;
        profileService.ImportAccessKey(TestAppHelper.CreateOfflineToken().ToAccessKey());
        var savedProfiles = new VpnProfileService(new Storage(new FileSystemStorageProvider(), folderPath),
            app.Descriptor, authenticationProvider: null);

        Assert.IsNotNull(savedProfiles.FindById(vpnProfile.VpnProfileId), "The next save wrote over the person's profile.");
    }
}
