using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Settings;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.Net.Toolkit.Storages;

namespace VpnHood.AppLogic.Test.Tests;

// The install's own id, in the device-only storage: made once, read as written, and moved there from the settings an
// older version kept it in.
[TestClass]
public class InstallIdStoreTest : TestAppBase
{
    private const string FileName = "install_id";

    [TestMethod]
    public void A_new_install_makes_its_id_once()
    {
        var noBackupStorage = CreateStorage();
        var settingsService = CreateSettingsService(CreateStorage());

        var installId = InstallIdStore.Load(noBackupStorage, settingsService);
        Assert.IsTrue(Guid.TryParse(installId, out _));
        Assert.AreEqual(installId, noBackupStorage.Read(FileName));
        Assert.AreEqual(installId, InstallIdStore.Load(noBackupStorage, settingsService));
    }

    [TestMethod]
    public void A_padded_id_is_read_as_it_is_and_one_that_is_not_an_id_is_made_again()
    {
        var noBackupStorage = CreateStorage();
        var settingsService = CreateSettingsService(CreateStorage());
        var installId = Guid.NewGuid();

        noBackupStorage.Write(FileName, $"  {installId.ToString().ToUpperInvariant()}\n");
        Assert.AreEqual(installId.ToString(), InstallIdStore.Load(noBackupStorage, settingsService));

        noBackupStorage.Write(FileName, "not an id");
        var newId = InstallIdStore.Load(noBackupStorage, settingsService);
        Assert.IsTrue(Guid.TryParse(newId, out _));
        Assert.AreEqual(newId, noBackupStorage.Read(FileName));
    }

    // An update that ended after it wrote the file and before the settings let the old id go, or a device-only id
    // beside one a backup brought back
    [TestMethod]
    [Obsolete("Migration (2026-10): remove with InstallIdStore.MigrateInstallId.")]
    public void The_device_only_id_wins_and_the_settings_let_theirs_go()
    {
        var settingsStorage = CreateStorage();
        var noBackupStorage = CreateStorage();
        var deviceOnlyId = Guid.NewGuid().ToString();
        noBackupStorage.Write(FileName, deviceOnlyId);
        var settingsService = CreateSettingsService(settingsStorage);
        settingsService.Settings.ClientId = Guid.NewGuid().ToString();
        settingsService.Save();

        Assert.AreEqual(deviceOnlyId, InstallIdStore.Load(noBackupStorage, settingsService));
        Assert.AreEqual(deviceOnlyId, noBackupStorage.Read(FileName));
        Assert.IsNull(CreateSettingsService(settingsStorage).Settings.ClientId, "The saved settings keep no id.");
    }

    [TestMethod]
    public void A_storage_that_cannot_be_written_fails_the_load()
    {
        var storagePath = Path.Combine(TestAppHelper.WorkingPath, "install_" + Guid.CreateVersion7());
        Directory.CreateDirectory(storagePath);
        var noBackupStorage = new Storage(new WriteRefusingStorageProvider(), storagePath);

        Assert.ThrowsExactly<IOException>(() =>
            InstallIdStore.Load(noBackupStorage, CreateSettingsService(CreateStorage())));
    }

    private Storage CreateStorage()
    {
        var storagePath = Path.Combine(TestAppHelper.WorkingPath, "install_" + Guid.CreateVersion7());
        Directory.CreateDirectory(storagePath);
        return new Storage(new FileSystemStorageProvider(), storagePath);
    }

    private static AppSettingsService CreateSettingsService(Storage storage)
    {
        return new AppSettingsService(storage, remoteSettingsUrl: null);
    }
}
