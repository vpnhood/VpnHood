using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Storages;

namespace VpnHood.AppLogic.App.Settings;

// The System proxy mode is gone. A file that still holds it as the name Device would not read, which would turn every
// setting back to its default; one from before the names holds it as the number 1. It goes through the storage, not the
// file, as tvOS keeps the app's files in its defaults.
[Obsolete("Migration (added 2026-11-29): remove after 2027-06, with its caller and the " +
          "Load_settings_saved_with_the_System_proxy_mode test.")]
internal static class ProxyModeSettingsMigration
{
    public static void MigrateSettings(Storage storage, string name)
    {
        try {
            var json = storage.Read(name);
            if (json == null)
                return;

            var root = JsonNode.Parse(json) ?? throw new InvalidDataException("The file holds no JSON.");
            if (root["UserSettings"]?["ProxySettings"] is not JsonObject proxySettings ||
                proxySettings["Mode"] is not JsonValue mode || !IsSystemMode(mode))
                return;

            proxySettings["Mode"] = "NoProxy";
            storage.Write(name, root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
            VhLogger.Instance.LogInformation("Turned the settings' System proxy mode into No proxy.");
        }
        catch (Exception ex) {
            // the load that follows reports an unreadable file its own way
            VhLogger.Instance.LogError(ex, "Could not turn the settings' System proxy mode into No proxy.");
        }
    }

    // the name in any case, as the enum's reader takes it, or the number from before the names
    private static bool IsSystemMode(JsonValue mode)
    {
        return mode.TryGetValue<string>(out var modeName)
            ? string.Equals(modeName, "Device", StringComparison.OrdinalIgnoreCase)
            : mode.TryGetValue<int>(out var modeNumber) && modeNumber == 1;
    }
}
