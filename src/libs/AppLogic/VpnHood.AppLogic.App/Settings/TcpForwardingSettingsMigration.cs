using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.App.Settings;

// TCP forwarding was named TcpProxy, and a file saved before the rename still carries the old keys; a lost UseTcpProxy
// would turn the user's switch off without a word.
[Obsolete("Migration (added 2026-11-07): remove after 2027-05, with its caller and the " +
          "Load_settings_saved_before_the_TcpForwarding_rename test.")]
internal static class TcpForwardingSettingsMigration
{
    // whether any of the settings' TcpProxy keys was renamed
    public static bool MigrateSettings(JsonNode root)
    {
        if (root["UserSettings"] is not JsonObject userSettings)
            return false;

        var isRenamed = RenameKey(userSettings, "UseTcpProxy", "UseTcpForwarding");
        isRenamed |= RenameKey(userSettings, "IsTcpProxyPrompted", "IsTcpForwardingPrompted");
        if (isRenamed)
            VhLogger.Instance.LogInformation("Renamed the TcpProxy keys of the settings.");

        return isRenamed;
    }

    // a key under both names keeps the new one's value
    private static bool RenameKey(JsonObject owner, string oldName, string newName)
    {
        if (!owner.TryGetPropertyValue(oldName, out var value))
            return false;

        owner.Remove(oldName);
        if (!owner.ContainsKey(newName))
            owner[newName] = value;

        return true;
    }
}
