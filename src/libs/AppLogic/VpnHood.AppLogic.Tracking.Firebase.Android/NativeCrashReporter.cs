using System.Globalization;
using System.Text;
using Android.Content;
using Firebase.Crashlytics;
using Microsoft.Extensions.Logging;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.Tracking.Firebase.Android;

/// <summary>
/// Reports the native crashes Android recorded for the app's processes since the last report: to the log, and to
/// Crashlytics while the person shares usage data.
/// </summary>
/// <remarks>
/// Crashlytics catches only Java and managed crashes; a native one - the .NET runtime's own fatal errors, which abort
/// the process - reaches only the store's own crash report, which leaves out the abort message that says why. The
/// runtime's aborts leave no such message either, but a line in the device's log, read while the log still has it.
/// </remarks>
internal static class NativeCrashReporter
{
    private const string PreferencesName = "vh_native_crash_reporter";
    private const string LastReportedKey = "last_reported_time";

    // abort_message in Android's tombstone.proto: a string at the message's top level
    private const int AbortMessageField = 14;

    // The runtime writes its error as it ends the process, a line or two and then the stack. Android's time of the end
    // comes after its tombstone, which a slow phone may take seconds to write; an older line, or one of an earlier
    // process of the same ID, would name a wrong cause
    private static readonly TimeSpan RuntimeErrorWindow = TimeSpan.FromSeconds(30);
    private const int MaxRuntimeErrorLines = 10;

    /// <summary>
    /// Reports the native crashes since the last report, from Android 11 on, in the app's own process only; a failure
    /// is logged. Call it off the main thread.
    /// </summary>
    /// <param name="tracker">The app's tracker, whose switch the report follows.</param>
    public static void Report(FirebaseAnalyticsTracker tracker)
    {
        try {
            ReportInternal(tracker);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not report the app's last native crashes.");
        }
    }

    private static void ReportInternal(FirebaseAnalyticsTracker tracker)
    {
        // Android records a process's end from 11 (API 30), and gives a native crash's tombstone from 12
        if (!OperatingSystem.IsAndroidVersionAtLeast(30))
            return;

        // one process reports for all of the package's, or a crash would be reported by each
        var context = Application.Context;
        if (Application.ProcessName != context.PackageName)
            return;

        var activityManager = (ActivityManager?)context.GetSystemService(Context.ActivityService)
            ?? throw new InvalidOperationException("Android gave no activity manager.");
        var preferences = context.GetSharedPreferences(PreferencesName, FileCreationMode.Private)
            ?? throw new InvalidOperationException("Android gave no preferences for the crash reporter.");

        var lastReported = preferences.GetLong(LastReportedKey, 0);
        var crashes = activityManager.GetHistoricalProcessExitReasons(packageName: null, pid: 0, maxNum: 0)
            .Where(x => (ApplicationExitInfoReason)x.Reason == ApplicationExitInfoReason.CrashNative &&
                        x.Timestamp > lastReported)
            .OrderBy(x => x.Timestamp)
            .ToArray();

        if (crashes.Length == 0)
            return;

        foreach (var crash in crashes) {
            var message = BuildMessage(crash);
            VhLogger.Instance.LogWarning("A process of the app ended in a native crash. {Message}", message);

            // one found while the switch is off is never sent, as Crashlytics' own
            if (tracker.IsEnabled)
                FirebaseCrashlytics.Instance.RecordException(new Java.Lang.Exception(message));
        }

        preferences.Edit()?.PutLong(LastReportedKey, crashes[^1].Timestamp)?.Apply();
    }

    private static string BuildMessage(ApplicationExitInfo crash)
    {
        var abortMessage = OperatingSystem.IsAndroidVersionAtLeast(31) ? TryReadAbortMessage(crash) : null;
        var runtimeError = VhInvoker.TryInvoke("read the .NET runtime's last error", LogLevel.Debug,
            () => TryReadRuntimeError(crash));
        var time = DateTimeOffset.FromUnixTimeMilliseconds(crash.Timestamp);

        // the memory the process held, where Android recorded it (it may not for a crash)
        var memory = crash.Rss > 0 ? $", {crash.Rss / 1024} MB resident" : "";
        return $"Native crash of {crash.ProcessName} by signal {crash.Status} at {time:u}{memory}: " +
               $"{abortMessage ?? "no abort message"}" + (runtimeError != null ? $", runtime: {runtimeError}" : "");
    }

    // What the runtime wrote as it ended that process, from the app's own part of the device's log, which an app may
    // read with no permission; null where the log has moved on
    private static string? TryReadRuntimeError(ApplicationExitInfo crash)
    {
        var startTime = DateTimeOffset.FromUnixTimeMilliseconds(crash.Timestamp) - RuntimeErrorWindow;
        var startTimeText = string.Create(CultureInfo.InvariantCulture,
            $"{startTime.ToUnixTimeSeconds()}.{startTime.Millisecond:D3}");

        using var process = Java.Lang.Runtime.GetRuntime()?.Exec(
            ["logcat", "-v", "raw", "-t", startTimeText, $"--pid={crash.Pid}", "-s", "DOTNET:E"]);
        if (process?.InputStream == null)
            return null;

        using var reader = new StreamReader(process.InputStream);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line && lines.Count < MaxRuntimeErrorLines)
            if (!line.StartsWith("--------- ", StringComparison.Ordinal)) // the log's own line where a buffer begins
                lines.Add(line.Trim());

        return lines.Count > 0 ? string.Join(" | ", lines) : null;
    }

    private static string? TryReadAbortMessage(ApplicationExitInfo crash)
    {
        using var stream = crash.TraceInputStream;
        if (stream == null)
            return null;

        using var memory = new MemoryStream();
        stream.CopyTo(memory);
        return ReadStringField(memory.GetBuffer().AsSpan(0, (int)memory.Length), AbortMessageField);
    }

    // A protobuf message's string field at its top level, the other fields skipped by their wire type.
    private static string? ReadStringField(ReadOnlySpan<byte> data, int fieldNumber)
    {
        var position = 0;
        while (position < data.Length) {
            var key = ReadVarint(data, ref position);
            switch (key & 7) {
                case 0:
                    ReadVarint(data, ref position);
                    break;
                case 1:
                    position += 8;
                    break;
                case 2:
                    var length = (int)ReadVarint(data, ref position);
                    if ((int)(key >> 3) == fieldNumber)
                        return Encoding.UTF8.GetString(data.Slice(position, length));
                    position += length;
                    break;
                case 5:
                    position += 4;
                    break;
                default:
                    throw new InvalidDataException($"The tombstone has a field of wire type {key & 7}.");
            }
        }

        return null;
    }

    private static ulong ReadVarint(ReadOnlySpan<byte> data, ref int position)
    {
        var value = 0UL;
        for (var shift = 0; shift < 64; shift += 7) {
            var b = data[position++];
            value |= (ulong)(b & 0x7F) << shift;
            if ((b & 0x80) == 0)
                return value;
        }

        throw new InvalidDataException("The tombstone has a varint longer than 64 bits.");
    }
}
