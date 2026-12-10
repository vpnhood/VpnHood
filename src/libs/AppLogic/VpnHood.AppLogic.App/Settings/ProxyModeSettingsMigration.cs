using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.App.Settings;

// The System proxy mode is gone. A file that still holds it as the name Device would not read, which would turn every
// setting back to its default; one from before the names holds it as the number 1.
[Obsolete("Migration (added 2026-11-29): remove after 2027-06, with its caller and the " +
          "Load_settings_saved_with_the_System_proxy_mode test.")]
internal static class ProxyModeSettingsMigration
{
    // whether the settings held the System mode, now No proxy
    public static bool MigrateSettings(JsonNode root)
    {
        if (root["UserSettings"]?["ProxySettings"] is not JsonObject proxySettings ||
            proxySettings["Mode"] is not JsonValue mode || !IsSystemMode(mode))
            return false;

        proxySettings["Mode"] = "NoProxy";
        VhLogger.Instance.LogInformation("Turned the settings' System proxy mode into No proxy.");
        return true;
    }

    // the name in any case, as the enum's reader takes it, or the number from before the names
    private static bool IsSystemMode(JsonValue mode)
    {
        return mode.TryGetValue<string>(out var modeName)
            ? string.Equals(modeName, "Device", StringComparison.OrdinalIgnoreCase)
            : mode.TryGetValue<int>(out var modeNumber) && modeNumber == 1;
    }
}
