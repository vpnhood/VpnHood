using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.Settings;
using VpnHood.AppLogic.App.Utils;
using VpnHood.Net.Toolkit.Logging;

namespace VpnHood.AppLogic.App.Settings;

// What the person's settings make of the app's own: the debug commands typed on the developer page, and the log they
// change, the app's and the VPN service's alike
internal static class UserSettingsExtensions
{
    public static bool HasDebugCommand(this UserSettings userSettings, string command)
    {
        if (string.IsNullOrEmpty(userSettings.DebugData1))
            return false;

        // check if the debug command is enabled
        return userSettings.DebugData1?.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            .Contains(command, StringComparer.OrdinalIgnoreCase) == true;
    }

    public static LogServiceOptions GetLogOptions(this UserSettings userSettings, LogServiceOptions appLogOptions,
        bool isDebug)
    {
        var logLevel = appLogOptions.MinLogLevel;
        if (userSettings.HasDebugCommand(DebugCommands.LogDebug) || isDebug) logLevel = LogLevel.Debug;
        if (userSettings.HasDebugCommand(DebugCommands.LogTrace)) logLevel = LogLevel.Trace;
        var logOptions = new LogServiceOptions {
            Enabled = appLogOptions.Enabled,
            MinLogLevel = logLevel,
            LogAnonymous = appLogOptions.LogAnonymous && !userSettings.HasDebugCommand(DebugCommands.LogShowIps),
            LogEventNames =
                LogService.GetLogEventNames(appLogOptions.LogEventNames, userSettings.DebugData1 ?? "").ToArray(),
            LogToFile = appLogOptions.LogToFile,
            AutoFlush = appLogOptions.AutoFlush
        };

        return logOptions;
    }
}
