using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.Updaters;
using VpnHood.AppHosting.Desktop.Daemon.Commands;

namespace VpnHood.AppLogic.Test.Tests;

// The status command's Update line: the newer version and how far its update has come, and whether it comes by itself
[TestClass]
public class StatusCommandTest
{
    private static readonly Version NewVersion = Version.Parse("9.0.950");

    [TestMethod]
    public void The_update_line_says_each_stage()
    {
        Assert.AreEqual("9.0.950 available", Describe(AppUpdateStage.Available, isAutomaticUpdateOn: true));
        Assert.AreEqual("9.0.950 available; automatic updates are off",
            Describe(AppUpdateStage.Available, isAutomaticUpdateOn: false));
        Assert.AreEqual("downloading 9.0.950: 42%",
            Describe(AppUpdateStage.Downloading, downloadedBytes: 42, totalBytes: 100));
        Assert.AreEqual("9.0.950 downloaded, installs while the VPN is disconnected",
            Describe(AppUpdateStage.Downloaded, isAutomaticUpdateOn: true));
        Assert.AreEqual("9.0.950 downloaded; automatic updates are off",
            Describe(AppUpdateStage.Downloaded, isAutomaticUpdateOn: false));
        Assert.AreEqual("installing 9.0.950", Describe(AppUpdateStage.Installing));
        Assert.AreEqual("updating to 9.0.950 failed: No space left.",
            Describe(AppUpdateStage.Failed, errorMessage: "No space left."));
    }

    // a router's update installs at its night's run, which downloads the release too, or once its VPN is disconnected
    [TestMethod]
    public void The_update_line_names_the_nights_install_where_there_is_one()
    {
        var time = new TimeOnly(4, 0);
        Assert.AreEqual($"9.0.950 available, installs around {time:t}",
            Describe(AppUpdateStage.Available, automaticUpdateTime: time));
        Assert.AreEqual($"9.0.950 downloaded, installs around {time:t} or once the VPN is disconnected",
            Describe(AppUpdateStage.Downloaded, automaticUpdateTime: time));
        Assert.AreEqual("9.0.950 available; automatic updates are off",
            Describe(AppUpdateStage.Available, isAutomaticUpdateOn: false, automaticUpdateTime: time));
        Assert.AreEqual("9.0.950 downloaded; automatic updates are off",
            Describe(AppUpdateStage.Downloaded, isAutomaticUpdateOn: false, automaticUpdateTime: time));
    }

    [TestMethod]
    public void The_state_line_says_the_windows_words()
    {
        Assert.AreEqual("Disconnected", StatusCommand.StateText(AppConnectionState.None));
        Assert.AreEqual("Connected", StatusCommand.StateText(AppConnectionState.Connected));
        Assert.AreEqual("Finding best server", StatusCommand.StateText(AppConnectionState.FindingBestServer));
        Assert.AreEqual("Finding network", StatusCommand.StateText(AppConnectionState.FindingReachableServer));
        Assert.AreEqual("Loading ad", StatusCommand.StateText(AppConnectionState.WaitingForAd));
    }

    // a state added without words would print its code name, run together
    [TestMethod]
    public void Every_state_has_words()
    {
        foreach (var state in Enum.GetValues<AppConnectionState>()) {
            var text = StatusCommand.StateText(state);
            Assert.IsFalse(text.Skip(1).Any(char.IsUpper), $"{state} prints \"{text}\"");
        }
    }

    [TestMethod]
    public void A_download_of_no_known_size_says_its_bytes()
    {
        var line = Describe(AppUpdateStage.Downloading, downloadedBytes: 5_000_000, totalBytes: null);
        StringAssert.StartsWith(line, "downloading 9.0.950: ");
        Assert.IsFalse(line.EndsWith('%'), line);
    }

    [TestMethod]
    public void No_newer_version_has_no_line()
    {
        Assert.IsNull(StatusCommand.Describe(null, isAutomaticUpdateOn: true, automaticUpdateTime: null));
        Assert.IsNull(StatusCommand.Describe(CreateStatus(VersionStatus.Latest, publishInfo: null, updateState: null),
            isAutomaticUpdateOn: true, automaticUpdateTime: null));
    }

    [TestMethod]
    public void An_app_whose_updater_is_not_the_notices_names_the_feeds_version()
    {
        var publishInfo = new PublishInfo {
            Version = NewVersion,
            UpdateInfoUrl = new Uri("https://localhost/update.json"),
            PackageUrl = new Uri("https://localhost/package"),
            InstallationPageUrl = new Uri("https://localhost/"),
            ReleaseDate = DateTime.UtcNow
        };

        Assert.AreEqual("9.0.950 available",
            StatusCommand.Describe(CreateStatus(VersionStatus.Old, publishInfo, updateState: null),
                isAutomaticUpdateOn: false, automaticUpdateTime: null));
    }

    private static string? Describe(AppUpdateStage stage, bool isAutomaticUpdateOn = true, long downloadedBytes = 0,
        long? totalBytes = null, string? errorMessage = null, TimeOnly? automaticUpdateTime = null)
    {
        var updateState = new AppUpdateState {
            Version = NewVersion,
            Stage = stage,
            DownloadedBytes = downloadedBytes,
            TotalBytes = totalBytes,
            ErrorMessage = errorMessage
        };

        return StatusCommand.Describe(CreateStatus(VersionStatus.Old, publishInfo: null, updateState),
            isAutomaticUpdateOn, automaticUpdateTime);
    }

    private static AppUpdaterStatus CreateStatus(VersionStatus versionStatus, PublishInfo? publishInfo,
        AppUpdateState? updateState)
    {
        return new AppUpdaterStatus {
            CheckedTime = DateTime.UtcNow,
            VersionStatus = versionStatus,
            PublishInfo = publishInfo,
            Prompt = false,
            UpdateState = updateState
        };
    }
}
