using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.Settings;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.App.Settings;

// 9.0.863 saved the kill switch as two switches, KillSwitch and KillSwitchLockdown. Its bool where the level is now
// fails the whole file's read, which puts every setting back to its default; and a lockdown read as the switch
// alone would lift its block at the next disconnect.
[Obsolete("Migration (added 2026-11-04): remove after 2027-05, with its caller and the " +
          "Load_settings_saved_with_the_two_kill_switch_switches test.")]
internal static class KillSwitchSettingsMigration
{
    private const string LockdownKey = "KillSwitchLockdown";

    // whether the settings held the two switches, now the level
    public static bool MigrateSettings(JsonNode root)
    {
        if (root["UserSettings"] is not JsonObject userSettings ||
            !userSettings.ContainsKey(LockdownKey) ||
            userSettings["KillSwitch"] is not JsonValue killSwitch ||
            !killSwitch.TryGetValue<bool>(out var isOn))
            return false;

        var isLockdown = userSettings[LockdownKey] is JsonValue lockdown &&
                         lockdown.TryGetValue<bool>(out var isLockdownOn) && isLockdownOn;
        var mode = !isOn ? KillSwitchMode.Off
            : isLockdown ? KillSwitchMode.Lockdown
            : KillSwitchMode.UntilDisconnect;
        userSettings["KillSwitch"] = mode.ToString();
        userSettings.Remove(LockdownKey);
        VhLogger.Instance.LogInformation("Moved the kill switch's two switches to its level. Level: {Level}", mode);
        return true;
    }
}
