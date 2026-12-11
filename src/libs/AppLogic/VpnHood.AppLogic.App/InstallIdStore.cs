using VpnHood.AppLogic.App.Settings;
using VpnHood.Net.Toolkit.Storages;

namespace VpnHood.AppLogic.App;

// The install's own random id, which the client id comes from where the device has none of its own
// (iOS, Windows, an Android without its id): in the device-only folder, so a device restored from a
// backup makes its own rather than sharing the old one's. Static: the app needs it before it is made.
internal static class InstallIdStore
{
    private const string FileName = "install_id";

    public static string Load(Storage noBackupStorage, AppSettingsService settingsService)
    {
#pragma warning disable CS0618 // Type or member is obsolete
        MigrateInstallId(noBackupStorage, settingsService);
#pragma warning restore CS0618 // Type or member is obsolete

        var savedId = TryRead(noBackupStorage);
        if (savedId != null)
            return savedId;

        var installId = Guid.NewGuid().ToString();
        noBackupStorage.Write(FileName, installId);
        return installId;
    }

    private static string? TryRead(Storage noBackupStorage)
    {
        return Guid.TryParse(noBackupStorage.Read(FileName)?.Trim(), out var installId)
            ? installId.ToString()
            : null;
    }

    // The id was ClientId in settings.json, which a backup carries; an update keeps it. The file is
    // written before the settings let it go, so an end between the two loses nothing.
    [Obsolete("Migration (2026-10): drop a few months after it ships, with its call in Load, " +
              "AppSettings.ClientId and the An_update_moves_the_install_id_out_of_the_settings test.")]
    private static void MigrateInstallId(Storage noBackupStorage, AppSettingsService settingsService)
    {
        var settings = settingsService.Settings;
        if (settings.ClientId is null)
            return;

        if (TryRead(noBackupStorage) is null)
            noBackupStorage.Write(FileName, settings.ClientId);
        settings.ClientId = null;
        settingsService.Save();
    }
}
