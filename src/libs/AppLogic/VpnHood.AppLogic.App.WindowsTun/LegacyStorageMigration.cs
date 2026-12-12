using System.Security.Principal;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using Microsoft.Win32;
using VpnHood.AppLogic.App.WindowsTun.WinNative;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.App.WindowsTun;

// The releases before the service kept the app's files in the person's own folder. The service's first
// start copies the newest such folder's files in, with its person's SID as the client id those releases
// went by. Only the known files, none reached through a link: the service is LocalSystem and the
// folder is the person's to shape. settings.json goes last, so a start cut short copies again.
// Only an administrator's folder: those releases ran elevated, so no other is one they used, and a
// standard user's could be planted - settings that turn on /remote-access, or a server of their own.
/// <summary>
/// Provides the copy of the app's files from the person's own folder, where the releases before the service kept them,
/// at the service's first start.
/// </summary>
/// <remarks>
/// It runs only as LocalSystem, as the service does, and only where the service's storage has no settings yet. It
/// copies only the known files, skipping those that are links, and only from an administrator's folder, as those
/// releases ran elevated; the settings go last, once the others are on the disk, so a start cut short before them, by a
/// crash or a power cut, copies again.
/// </remarks>
[Obsolete("Migration (2026-09): drop a few months after it ships, with its calls in Connect.Windows.Web " +
          "and Client.Windows.Web and LegacyStorageMigrationTest.")]
public static class LegacyStorageMigration
{
    private const string SettingsFileName = "settings.json";

    private static readonly string[] FileNames = [
        @"profiles\vpn_profiles.json",
        @"splits\ips_via_app\includes.txt", @"splits\ips_via_app\excludes.txt", @"splits\ips_via_app\blocks.txt",
        @"splits\ips_via_device\includes.txt", @"splits\ips_via_device\excludes.txt",
        @"splits\domains\includes.txt", @"splits\domains\excludes.txt", @"splits\domains\blocks.txt",
        // the sign-in, where the app has one (the portal's session), and the account it last read
        @"account\portalSession.json", @"account\account.json"
    ];

    // A person's debug commands stay behind: the service is every administrator's.
    private static readonly string[] DroppedUserSettings = ["DebugData1", "DebugData2"];
    private static readonly TimeSpan MoveHoldTimeout = TimeSpan.FromSeconds(1);

    /// <summary>Copies the newest such folder's files into the service's storage, logging a failure.</summary>
    /// <param name="storagePath">The service's storage.</param>
    /// <param name="legacyFolderName">The name of the folder the older releases kept the files in.</param>
    public static void TryImport(string storagePath, string legacyFolderName)
    {
        try {
            using var identity = WindowsIdentity.GetCurrent();
            if (identity.IsSystem)
                Import(storagePath, legacyFolderName, ReadProfiles(), OfflineAdministrators.IsMember);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not copy the settings of an earlier release, so the app starts without them.");
        }
    }

    // The rules, with the machine's profile list and group check handed in.
    internal static void Import(string storagePath, string legacyFolderName,
        IReadOnlyList<(string Sid, string ProfilePath)> profiles, Func<string, bool> isAdministrator)
    {
        var settingsFilePath = Path.Combine(storagePath, SettingsFileName);
        var folderName = Path.Combine("AppData", "Local", legacyFolderName);
        if (File.Exists(settingsFilePath) || FindNewest(profiles, folderName, isAdministrator) is not { } legacy)
            return;

        foreach (var fileName in FileNames) {
            if (GetPlainFile(legacy.ProfilePath, Path.Combine(folderName, fileName)) is not { } sourcePath)
                continue;

            var filePath = Path.Combine(storagePath, fileName);
            Directory.CreateDirectory(Path.GetDirectoryName(filePath) ??
                                      throw new InvalidOperationException($"The file has no folder: {filePath}"));
            WriteFlushed(filePath, File.ReadAllBytes(sourcePath));
        }

        var settings = JsonNode.Parse(File.ReadAllText(legacy.SettingsFilePath)) ??
                       throw new InvalidOperationException("The earlier release's settings are empty.");
        settings["ClientId"] = legacy.Sid;
        if (settings["UserSettings"] is JsonObject userSettings)
            foreach (var name in DroppedUserSettings)
                userSettings.Remove(name);

        Directory.CreateDirectory(storagePath);
        WriteSettings(settingsFilePath, settings.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        VhLogger.Instance.LogInformation("Copied the settings of an earlier release from {ProfilePath}.", legacy.ProfilePath);
    }

    // Whole or not at all, and on the disk before their name: the settings file marks the copy done, so one a crash or
    // a power cut left in part would count as copied and never be copied again
    private static void WriteSettings(string settingsFilePath, string json)
    {
        var tempFilePath = $"{settingsFilePath}.{Guid.NewGuid():N}.tmp";
        try {
            WriteFlushed(tempFilePath, Encoding.UTF8.GetBytes(json));
            MoveWaitingOutHold(tempFilePath, settingsFilePath);
        }
        catch {
            VhUtils.TryDeleteFile(tempFilePath);
            throw;
        }
    }

    // A scanner may hold a new file a moment, which the move meets as a conflict: it is tried again for a second, as
    // FileUtils' own atomic write does, so the copy is not lost to defaults the app would write next
    private static void MoveWaitingOutHold(string tempFilePath, string filePath)
    {
        // don't use fast date time, it's not accurate enough
        var startTime = DateTime.UtcNow;
        while (true) {
            try {
                File.Move(tempFilePath, filePath, overwrite: true);
                return;
            }
            catch (Exception ex) when (ex is UnauthorizedAccessException or IOException and not FileNotFoundException
                                           and not DirectoryNotFoundException &&
                                       DateTime.UtcNow - startTime < MoveHoldTimeout) {
                Thread.Sleep(50);
            }
        }
    }

    // On the disk when it returns, not in the system's cache: the settings, written last, must not reach it first
    private static void WriteFlushed(string filePath, ReadOnlySpan<byte> bytes)
    {
        using var stream = new FileStream(filePath, FileMode.Create, FileAccess.Write, FileShare.None);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    // Windows' profile list, which pairs each profile folder with its person's SID.
    private static IReadOnlyList<(string Sid, string ProfilePath)> ReadProfiles()
    {
        using var profileList = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\ProfileList");
        if (profileList == null)
            return [];

        var profiles = new List<(string Sid, string ProfilePath)>();
        foreach (var sid in profileList.GetSubKeyNames()) {
            using var profile = profileList.OpenSubKey(sid);
            if (profile?.GetValue("ProfileImagePath") is string profilePath)
                profiles.Add((sid, profilePath));
        }

        return profiles;
    }

    // The administrator whose folder changed last.
    private static (string ProfilePath, string Sid, string SettingsFilePath)? FindNewest(
        IReadOnlyList<(string Sid, string ProfilePath)> profiles, string folderName, Func<string, bool> isAdministrator)
    {
        (string ProfilePath, string Sid, string SettingsFilePath)? newest = null;
        foreach (var (sid, profilePath) in profiles) {
            if (GetPlainFile(profilePath, Path.Combine(folderName, SettingsFileName)) is not { } settingsFilePath ||
                !IsAdministrator(sid, isAdministrator))
                continue;

            if (newest is not { } current ||
                File.GetLastWriteTimeUtc(settingsFilePath) > File.GetLastWriteTimeUtc(current.SettingsFilePath))
                newest = (profilePath, sid, settingsFilePath);
        }

        return newest;
    }

    // A SID whose groups cannot be read is not taken for an administrator's.
    private static bool IsAdministrator(string sid, Func<string, bool> isAdministrator)
    {
        try {
            return isAdministrator(sid);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex, "Could not read the groups of {Sid}, so its folder is passed over.", sid);
            return false;
        }
    }

    // The file, or null when it is missing or any folder on its way is a junction or a link. The way is the person's
    // part, below the profile folder: that folder and its parents are the system's and its administrators', and a
    // profile moved by a junction is still theirs.
    private static string? GetPlainFile(string profilePath, string relativePath)
    {
        var parts = relativePath.Split(Path.DirectorySeparatorChar);
        var path = profilePath;
        for (var i = 0; i < parts.Length; i++) {
            path = Path.Combine(path, parts[i]);
            FileSystemInfo info = i < parts.Length - 1 ? new DirectoryInfo(path) : new FileInfo(path);
            if (!info.Exists || info.Attributes.HasFlag(FileAttributes.ReparsePoint))
                return null;
        }

        return path;
    }
}
