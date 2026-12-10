using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.Settings;
using VpnHood.AppLogic.App.VpnProfiles;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Storages;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.App.Settings;

/// <summary>
/// Provides the app's settings, read from the storage at the app's start (<see cref="VpnHoodApp.SettingsService"/>):
/// a file that cannot be read is logged and replaced by the defaults.
/// </summary>
public class AppSettingsService
{
    private const string FileNameSettings = "settings.json";
    private readonly Storage _storage;
    private readonly Lock _saveLock = new();

    // The start's fetch of the remote settings, which the app's close ends: it may write the storage no more after it
    private readonly CancellationTokenSource _remoteSettingsCts = new();
    private readonly Uri? _remoteSettingsUrl;
    private Task _remoteSettingsFetch = Task.CompletedTask;

    // fetched again when gone, so plain files on every platform, not the storage's
    private string RemoteSettingsFilePath => Path.Combine(_storage.FolderPath, "remote_settings.json");
    private string PromotionFolderPath => Path.Combine(_storage.FolderPath, "promotions");

    internal event EventHandler? BeforeSave;
    internal AppSettings Settings { get; }
    internal UserSettings UserSettings => Settings.UserSettings;
    internal UserSettings OldUserSettings { get; private set; }
    internal RemoteSettings? RemoteSettings { get; private set; }
    internal SplitIpViaAppSettings SplitIpViaAppSettings { get; }
    internal SplitIpViaDeviceSettings SplitIpViaDeviceSettings { get; }
    internal SplitDomainSettings SplitDomainSettings { get; }

    internal AppSettingsService(Storage storage, Uri? remoteSettingsUrl)
    {
        _storage = storage;

        // A file that cannot be read is replaced by defaults - a new client id among them - so the
        // failure must at least be in the log, or a device that keeps forgetting its settings has
        // nothing to show for it.
        Settings = (ReadMigratedSettings(storage) is { } settingsJson ? TryReadSettings(settingsJson) : null) ??
                   new AppSettings();
        Settings.AppSettingsService = this;
        var splitStorage = storage.OpenStorage("splits");
        SplitIpViaAppSettings = new SplitIpViaAppSettings(splitStorage.OpenStorage("ips_via_app"));
        SplitIpViaDeviceSettings = new SplitIpViaDeviceSettings(splitStorage.OpenStorage("ips_via_device"));
        SplitDomainSettings = new SplitDomainSettings(splitStorage.OpenStorage("domains"));
        // a copy, as each save makes: the object itself was changed in place, by the app or a UI in its process, and
        // the first save of a run judged the change against itself, so it saw none
        OldUserSettings = JsonUtils.JsonClone(Settings.UserSettings);

        // the remote settings as last fetched; the fetch itself waits for the app, which ends it
        _remoteSettingsUrl = remoteSettingsUrl;
        if (remoteSettingsUrl != null)
            RemoteSettings = JsonUtils.TryDeserializeFile<RemoteSettings>(RemoteSettingsFilePath);
    }

    // Once, the app made: the remote settings are fetched in the background. The fetch's task never fails
    internal Task StartRemoteSettingsFetch()
    {
        if (_remoteSettingsUrl is { } remoteSettingsUrl)
            _remoteSettingsFetch = Task.Run(() => TryUpdateRemoteSettings(remoteSettingsUrl, _remoteSettingsCts.Token));

        return _remoteSettingsFetch;
    }

    // The app's close: the fetch ends, as it may write the storage no more; the task, which never fails, completes once
    // a write under way has ended, for the graceful close to await
    internal Task EndRemoteSettingsFetch()
    {
        _remoteSettingsCts.TryCancel();
        return _remoteSettingsFetch;
    }

    // The settings file with every migration of an older version's, on one read of it, written once, whole. The load
    // reads the result whether or not that write worked: one that failed, on a full disk say, leaves the old file,
    // whose old keys fail the read or are lost on it, and the next save writes the result. Null where there is no file
    // or it cannot be read.
    private static string? ReadMigratedSettings(Storage storage)
    {
        string? json;
        try {
            json = storage.Read(FileNameSettings);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not read the settings.");
            return null;
        }

        if (json == null)
            return null;

        string migratedJson;
        try {
            var root = JsonNode.Parse(json) ?? throw new InvalidDataException("The file holds no JSON.");
#pragma warning disable CS0618 // Type or member is obsolete
            var isMigrated = ClientProfileMigration.MigrateSettings(root);
            isMigrated |= KillSwitchSettingsMigration.MigrateSettings(root);
            isMigrated |= TcpForwardingSettingsMigration.MigrateSettings(root);
            isMigrated |= ProxyModeSettingsMigration.MigrateSettings(root);
#pragma warning restore CS0618 // Type or member is obsolete
            if (!isMigrated)
                return json;

            migratedJson = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true });
        }
        catch (Exception ex) {
            // the load that follows reports an unreadable file its own way
            VhLogger.Instance.LogError(ex, "Could not migrate the settings.");
            return json;
        }

        try {
            storage.Write(FileNameSettings, migratedJson);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not write the migrated settings; the next save writes them.");
        }

        return migratedJson;
    }

    private static AppSettings? TryReadSettings(string json)
    {
        try {
            return JsonUtils.Deserialize<AppSettings>(json);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not read the settings.");
            return null;
        }
    }

    // get promotion image file path if exists
    internal string? PromotionImageFilePath {
        get {
            if (RemoteSettings?.PromotionImageUrl is null)
                return null;

            var filePath = BuildPromoteImageFilePath(RemoteSettings.PromotionImageUrl);
            return File.Exists(filePath) ? filePath : null;
        }
    }

    internal string BuildPromoteImageFilePath(Uri imageUrl)
    {
        return Path.Combine(PromotionFolderPath, BuildPromoteImageFileName(imageUrl));
    }

    // By the image's address: a new promotion whose image did not come yet shows none, where it showed the last
    // promotion's image of the same kind
    internal static string BuildPromoteImageFileName(Uri imageUrl)
    {
        var urlHash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(imageUrl.AbsoluteUri)))[..16];
        return $"image-{urlHash}{Path.GetExtension(imageUrl.AbsolutePath)}";
    }

    /// <summary>
    /// Saves the settings: it sets off applying them to the running app, some of them only at the next connect, then
    /// writes them with the time of the save (<see cref="AppSettings.ConfigTime"/>).
    /// </summary>
    /// <exception cref="UnauthorizedAccessException">The process may not write the file.</exception>
    /// <exception cref="IOException">
    /// The file could not be written, as where the device keeps too little room for it.
    /// </exception>
    public void Save()
    {
        BeforeSave?.Invoke(this, EventArgs.Empty);
        OldUserSettings = JsonUtils.JsonClone(UserSettings);
        lock (_saveLock) {
            Settings.ConfigTime = DateTime.UtcNow; // full precision: the change detection above (see AppSettings)
            var json = JsonSerializer.Serialize(Settings, new JsonSerializerOptions { WriteIndented = true });
            _storage.Write(FileNameSettings, json);
        }
    }

    private async Task TryUpdateRemoteSettings(Uri url, CancellationToken cancellationToken)
    {
        try {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(cts.Token, cancellationToken);
            await UpdateRemoteSettings(url, linkedCts.Token).Vhc();
        }
        catch (Exception ex) {
            VhLogger.Instance.LogDebug(ex, "Failed to update remote settings.");
        }
    }

    private async Task UpdateRemoteSettings(Uri url, CancellationToken cancellationToken)
    {
        VhLogger.Instance.LogDebug("Fetching remote options...");
        var httpClient = new HttpClient();
        // the request's own wait too: a stack that does not end its lookup at the token, as Android's, would hold the
        // app's graceful close for minutes
        var json = await httpClient.GetStringAsync(url, cancellationToken).WaitAsync(cancellationToken).Vhc();
        RemoteSettings = JsonUtils.Deserialize<RemoteSettings>(json);

        // whole or not at all: the app's close cancels the write, which would leave the copy cut short
        await FileUtils.WriteAllTextAtomicAsync(RemoteSettingsFilePath, json, cancellationToken).Vhc();
        VhLogger.Instance.LogDebug("Remote update successfully.");

        // download promotion image
        await VhInvoker.TryInvokeAsync("update the promotion image", LogLevel.Debug, () =>
            UpdatePromoteImage(httpClient, RemoteSettings.PromotionImageUrl, cancellationToken)).Vhc();
    }

    private async Task UpdatePromoteImage(HttpClient httpClient, Uri? url, CancellationToken cancellationToken)
    {
        // the app's close may have come since the settings' write, as its storage may have gone with it
        cancellationToken.ThrowIfCancellationRequested();

        // delete all existing promotion images
        if (url == null) {
            if (Directory.Exists(PromotionFolderPath))
                Directory.Delete(PromotionFolderPath, true);
            return;
        }

        // download new promotion image, whole before it is in place; then the older promotions' images go
        Directory.CreateDirectory(PromotionFolderPath);
        VhLogger.Instance.LogDebug("Downloading promotion image from {0}", url);
        var imageBytes = await httpClient.GetByteArrayAsync(url, cancellationToken).WaitAsync(cancellationToken).Vhc();
        var fileName = BuildPromoteImageFilePath(url);
        await FileUtils.WriteAllBytesAtomicAsync(fileName, imageBytes, cancellationToken).Vhc();
        foreach (var oldFile in Directory.EnumerateFiles(PromotionFolderPath).Where(x => x != fileName))
            VhUtils.TryDeleteFile(oldFile);

        VhLogger.Instance.LogDebug("Promotion image saved to {0}", fileName);
    }
}