using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.App.VpnProfiles;

// VpnProfile was named ClientProfile, and a file saved before the rename still carries the old keys. The keys are renamed
// in the file's JSON, which its service writes and loads.
[Obsolete("Migration (added 2026-09-26): remove after 2027-03, with its two callers and the " +
          "Load_files_saved_before_the_VpnProfile_rename test.")]
internal static class ClientProfileMigration
{
    // whether any profile's key was renamed
    public static bool MigrateProfiles(JsonNode root)
    {
        return Migrate(root is JsonArray profiles ? profiles.OfType<JsonObject>() : []);
    }

    // whether any of the settings' keys was renamed
    public static bool MigrateSettings(JsonNode root)
    {
        return Migrate(root["UserSettings"] is JsonObject userSettings ? [userSettings] : []);
    }

    private static bool Migrate(IEnumerable<JsonObject> owners)
    {
        var isRenamed = false;
        foreach (var owner in owners) {
            isRenamed |= RenameKey(owner, "ClientProfileId", "VpnProfileId");
            isRenamed |= RenameKey(owner, "ClientProfileName", "VpnProfileName");
        }

        if (isRenamed)
            VhLogger.Instance.LogInformation("Renamed the ClientProfile keys.");

        return isRenamed;
    }

    private static bool RenameKey(JsonObject owner, string oldName, string newName)
    {
        if (!owner.TryGetPropertyValue(oldName, out var value))
            return false;

        owner.Remove(oldName);
        owner[newName] = value;
        return true;
    }
}
