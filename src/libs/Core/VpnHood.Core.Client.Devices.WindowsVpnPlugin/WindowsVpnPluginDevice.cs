using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Client.Abstractions;
using VpnHood.Core.Client.Devices.Abstractions;
using VpnHood.Core.Client.Devices.Abstractions.UiContexts;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Messaging;
using VpnHood.Net.Quic.MsQuic;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Utils;
using Windows.ApplicationModel;
using Windows.Networking.Vpn;

namespace VpnHood.Core.Client.Devices.WindowsVpnPlugin;

/// <summary>
/// Represents the app's side of the Windows VPN plug-in: Windows owns the virtual interface and launches the package's
/// VPN host when this device connects its <c>VpnPlugInProfile</c>; the app reaches that host through the package's app
/// service, which Windows runs in it.
/// </summary>
public sealed class WindowsVpnPluginDevice : IDevice
{
    // Windows dials no plug-in profile without a server (RAS 749), though the plug-in holds the real
    // servers: TEST-NET-1, never routed, as on iOS.
    private const string PlaceholderServerAddress = "192.0.2.1";
    private const int InvalidHandleHResult = unchecked((int)0x80070006);

    // Windows routes the physical adapter's own DNS servers around the channel while it is connected, by host routes,
    // and the channel's host route for one it carries (WindowsVpnPluginAdapter) wins only by the interface metric:
    // Windows gives the VPN 55, above an Ethernet's 15, unless the profile's phonebook entry names one. No API sets
    // it; the entry is in the package's own phonebook (AddProfile), a file in the app's LocalState.
    private const int InterfaceMetric = 1;
    private const string PhonebookFileName = "rasphone.pbk";

    // Windows' dial has no limit of its own: after a hibernate took Windows' teardown half-way, the next dial did not
    // reach the plug-in at all, and a dial after its cancel connected. A dial reaches the plug-in within seconds - and
    // up to 15 s more while Windows still ends a dial cancelled before - which then writes a live state to its status
    // file, so one that has not by HandoffTimeout is cancelled. One the plug-in took up fails only past the plug-in's
    // own wait for its session: a dial cancelled while the plug-in's Connect runs has Windows end the package's
    // container 5 s on, the app's process with it.
    private static readonly TimeSpan HandoffTimeout = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan HandoffPollInterval = TimeSpan.FromMilliseconds(500);

    /// <summary>
    /// The VPN plug-in's wait for its session at a connect (<c>WindowsVpnPluginService</c>), which a dial outlasts: 60
    /// seconds.
    /// </summary>
    public static readonly TimeSpan PluginConnectTimeout = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan DialTimeout = PluginConnectTimeout + TimeSpan.FromSeconds(30);
    private readonly string _profileName;

    /// <summary>
    /// Initializes a new instance of the <see cref="WindowsVpnPluginDevice"/> class.
    /// </summary>
    /// <param name="profileName">The profile's name in Windows' VPN settings and quick settings: the app's name.</param>
    /// <exception cref="ArgumentException"><paramref name="profileName"/> is empty.</exception>
    /// <exception cref="ArgumentNullException"><paramref name="profileName"/> is <see langword="null"/>.</exception>
    /// <exception cref="InvalidOperationException">The process does not run from the package.</exception>
    public WindowsVpnPluginDevice(string profileName)
    {
        ArgumentException.ThrowIfNullOrEmpty(profileName);
        _profileName = profileName;
        VpnServiceConfigFolder = WindowsVpnPluginFolders.VpnServiceFolder;
    }

    /// <inheritdoc/>
    /// <remarks>It is <c>vpn-service</c> in the package's LocalState (<see cref="WindowsVpnPluginFolders"/>).</remarks>
    public string VpnServiceConfigFolder { get; }

    /// <inheritdoc/>
    /// <remarks>It is the same folder as the config folder.</remarks>
    public string VpnServiceDataFolder => VpnServiceConfigFolder;

    /// <inheritdoc/>
    public bool IsTv => false;

    /// <inheritdoc/>
    /// <remarks><see cref="RequestVpnService"/> only makes the profile, with no prompt.</remarks>
    public bool IsWaitingForVpnPermission => false;

    /// <inheritdoc/>
    public bool IsExcludeAppsSupported => false;

    /// <inheritdoc/>
    public bool IsIncludeAppsSupported => false;

    /// <inheritdoc/>
    public bool IsBindProcessToVpnSupported => false;

    /// <inheritdoc/>
    public bool IsQuicSupported => MsQuicClient.IsSupported;

    /// <inheritdoc/>
    /// <remarks>
    /// Not the app's: nothing of the package runs at boot, and the app's window, closed, waits only while the VPN is
    /// up. Nor Windows' own Always On (the profile's AlwaysOn, and the person's "Connect automatically"): it would start
    /// the VPN host without the app, which Windows freezes between VPN events while no app holds it.
    /// </remarks>
    public bool IsAlwaysOnSupported => false;

    /// <inheritdoc/>
    /// <remarks>None: the sandbox cannot reach the Windows Filtering Platform, and Windows' own lockdown is set only by MDM.</remarks>
    public IVpnKillSwitch? KillSwitch => null;

    /// <inheritdoc/>
    public string OsInfo => Environment.OSVersion + ", " + (Environment.Is64BitOperatingSystem ? "64-bit" : "32-bit");

    /// <inheritdoc/>
    /// <remarks>As Chrome says it here, whose NT version reads 10.0 on Windows 11 too.</remarks>
    public DeviceUserAgentInfo UserAgentInfo { get; } = new() {
        Platform = $"Windows NT {Environment.OSVersion.Version.ToString(2)}" +
                   (Environment.Is64BitOperatingSystem ? "; Win64; x64" : ""),
        Browser = DeviceUserAgentInfo.GetChromeBrowser(isMobile: false)
    };

    /// <inheritdoc/>
    public DeviceMemInfo MemInfo {
        get {
            var gcMemoryInfo = GC.GetGCMemoryInfo();
            return new DeviceMemInfo {
                TotalMemory = gcMemoryInfo.TotalAvailableMemoryBytes,
                AvailableMemory = gcMemoryInfo.TotalAvailableMemoryBytes - gcMemoryInfo.MemoryLoadBytes
            };
        }
    }

    /// <inheritdoc/>
    /// <remarks>The VPN plug-in cannot split by app, so it always throws <see cref="NotSupportedException"/>.</remarks>
    public Task<IReadOnlyList<DeviceAppInfo>> GetInstalledApps(CancellationToken cancellationToken) =>
        throw new NotSupportedException("App filtering is not supported by the Windows VPN plug-in.");

    /// <inheritdoc/>
    /// <remarks>
    /// It makes the package's VPN profile where Windows has none, in place of one of its name that is not this package's
    /// or has no server, which it disconnects and removes first; there is no prompt.
    /// </remarks>
    public async Task RequestVpnService(IUiContext? uiContext, TimeSpan timeout, CancellationToken cancellationToken)
    {
        _ = await GetOrCreateProfile(cancellationToken).Vhc();
    }

    /// <inheritdoc/>
    /// <remarks>
    /// It disconnects the profile first where Windows holds it connected, so the VPN host starts afresh with the new
    /// options, then dials it and waits for the dial's end, which comes once the VPN host's session is up or has failed,
    /// not merely once the start is under way. Where the VPN host has not taken the dial up within about 30 seconds,
    /// Windows is asked to cancel it, though it may finish later; past that, the dial has up to the plug-in's own wait
    /// for its session (<see cref="PluginConnectTimeout"/>) and 30 seconds more. Either limit fails it with
    /// <see cref="TimeoutException"/>.
    /// </remarks>
    public async Task StartVpnService(CancellationToken cancellationToken)
    {
        var profile = await GetOrCreateProfile(cancellationToken).Vhc();
        var agent = new VpnManagementAgent();

        // A plug-in profile can survive an app or package restart and reconnect with a stale service
        // configuration. Force a fresh activation after VpnServiceManager writes vpn.config.
        var connectionStatus = TryGetConnectionStatus(profile);
        if (connectionStatus != VpnManagementConnectionStatus.Disconnected) {
            if (connectionStatus is not null)
                await agent.DisconnectProfileAsync(profile).AsTask(cancellationToken).Vhc();

            await WaitForDisconnected(agent, cancellationToken).Vhc();
            profile = await GetOrCreateProfile(cancellationToken).Vhc();
        }

        await SetInterfaceMetric(cancellationToken).Vhc();

        // A connect the VPN host took up ends in its status file, whose reason the manager reports - the server's
        // refusal, say - rather than Windows' bare status; one it never reached is Windows' own failure. Its
        // AlreadyConnected, for a profile that read disconnected above, is Windows' VPN service stuck on a connection
        // it lost - as after a hibernate took its teardown half-way - which nothing the app calls ends.
        var statusFilePath = Path.Combine(VpnServiceConfigFolder, ClientOptions.VpnStatusFileName);
        var connectTime = DateTime.UtcNow;
        var status = await DialProfile(agent, profile, statusFilePath, connectTime, cancellationToken).Vhc();
        if (status != VpnManagementErrorStatus.Ok && File.GetLastWriteTimeUtc(statusFilePath) < connectTime)
            throw new InvalidOperationException(status == VpnManagementErrorStatus.AlreadyConnected
                ? "Windows' VPN service is stuck on an earlier connection and refuses a new one. " +
                  "Restarting the computer clears it."
                : $"Windows could not connect the VPN profile. Status: {status}");
    }

    // The dial's operation may ignore the cancel asked of it, so each wait ends by itself.
    private static async Task<VpnManagementErrorStatus> DialProfile(VpnManagementAgent agent, VpnPlugInProfile profile,
        string statusFilePath, DateTime connectTime, CancellationToken cancellationToken)
    {
        using var dialCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var dialTask = agent.ConnectProfileAsync(profile).AsTask(dialCts.Token);
        try {
            if (!await WaitForHandoff(dialTask, statusFilePath, connectTime, cancellationToken).Vhc())
                throw new TimeoutException(
                    $"Windows did not hand the dial to the VPN plug-in in {HandoffTimeout.TotalSeconds} seconds.");

            return await WaitForDial(dialTask, cancellationToken).Vhc();
        }
        catch (TimeoutException) {
            await dialCts.CancelAsync().Vhc();
            throw;
        }
    }

    private static async Task<VpnManagementErrorStatus> WaitForDial(Task<VpnManagementErrorStatus> dialTask,
        CancellationToken cancellationToken)
    {
        try {
            return await dialTask.WaitAsync(DialTimeout, cancellationToken).Vhc();
        }
        catch (TimeoutException ex) {
            throw new TimeoutException(
                $"Windows did not finish dialing the VPN profile in {DialTimeout.TotalSeconds} seconds.", ex);
        }
    }

    // True once the VPN host has taken the dial up, or the dial has ended first; false at HandoffTimeout.
    private static async Task<bool> WaitForHandoff(Task dialTask, string statusFilePath, DateTime connectTime,
        CancellationToken cancellationToken)
    {
        var deadline = connectTime + HandoffTimeout;
        while (!dialTask.IsCompleted && !await IsTakenUp(statusFilePath, connectTime, cancellationToken).Vhc()) {
            if (DateTime.UtcNow > deadline)
                return false;

            await Task.WhenAny(dialTask, Task.Delay(HandoffPollInterval, cancellationToken)).Vhc();
            cancellationToken.ThrowIfCancellationRequested();
        }

        return true;
    }

    // The VPN host's status file holds a live state written since the dial began: the app writes only None and Disposed
    // there, and a session that ended before the dial - its close may run on after a wake - only Disconnecting and
    // Disposed. A file being written reads as not yet.
    private static async Task<bool> IsTakenUp(string statusFilePath, DateTime connectTime,
        CancellationToken cancellationToken)
    {
        try {
            if (File.GetLastWriteTimeUtc(statusFilePath) < connectTime)
                return false;

            await using var stream = new FileStream(statusFilePath, FileMode.Open, FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete);

            var connectionInfo = await JsonSerializer
                .DeserializeAsync<ConnectionInfo>(stream, cancellationToken: cancellationToken).Vhc();

            return connectionInfo is not null &&
                   connectionInfo.ClientState is not (ClientState.None or ClientState.Disconnecting or ClientState.Disposed);
        }
        catch (Exception ex) when (ex is IOException or JsonException) {
            return false;
        }
    }

    private async Task WaitForDisconnected(VpnManagementAgent agent, CancellationToken cancellationToken)
    {
        for (var retry = 0; retry < 50; retry++) {
            var profile = await FindProfile(agent, cancellationToken).Vhc();
            if (profile is null || TryGetConnectionStatus(profile) == VpnManagementConnectionStatus.Disconnected)
                return;

            await Task.Delay(200, cancellationToken).Vhc();
        }

        throw new TimeoutException("Windows did not disconnect the previous VPN plug-in session.");
    }

    // Before a dial, which reads the entry: a DNS server the physical adapter uses too is reached around the VPN
    // otherwise, so a failure says so, but the VPN still connects.
    private async Task SetInterfaceMetric(CancellationToken cancellationToken)
    {
        var phonebookPath = Path.Combine(WindowsVpnPluginFolders.LocalFolder, PhonebookFileName);
        try {
            // Latin-1 maps each byte to one char and back, so the rest stays as Windows wrote it
            var text = await File.ReadAllTextAsync(phonebookPath, Encoding.Latin1, cancellationToken).Vhc();
            var entry = Regex.Match(text, $@"(?ms)^\[{Regex.Escape(_profileName)}\]\r?$.*?(?=^\[|\z)");
            if (!entry.Success)
                throw new InvalidDataException("The phonebook has no entry for the VPN profile.");

            const string metricPattern = @"(?m)^(IpInterfaceMetric|Ipv6InterfaceMetric)=\d+";
            if (Regex.Matches(entry.Value, metricPattern).Count != 2)
                throw new InvalidDataException("The VPN profile's phonebook entry has no interface metric for each IP version.");

            var newEntry = Regex.Replace(entry.Value, metricPattern, $"$1={InterfaceMetric}");
            if (newEntry == entry.Value)
                return;

            // whole, as Latin-1, so a cut leaves the phonebook, with every other entry in it, as it was
            var newText = text[..entry.Index] + newEntry + text[(entry.Index + entry.Length)..];
            await FileUtils.WriteAllBytesAtomicAsync(phonebookPath, Encoding.Latin1.GetBytes(newText), cancellationToken)
                .Vhc();

            VhLogger.Instance.LogInformation("The VPN profile's interface metric is set. Metric: {Metric}", InterfaceMetric);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogWarning(ex,
                "Could not set the VPN profile's interface metric, so a DNS server the physical adapter uses too is reached around the VPN.");
        }
    }

    /// <summary>
    /// Gets a VPN profile's connection status as Windows holds it now, which the profile reads through its connection.
    /// </summary>
    /// <param name="profile">The profile, as Windows' VPN management agent listed it.</param>
    /// <returns>
    /// The status, or <see langword="null"/> where Windows took the profile out of its connection after it was listed:
    /// the status went with that connection (<c>0x80070006</c>, the handle is invalid), and the next list tells.
    /// </returns>
    // the app's switch to another server meets a profile in that moment
    public static VpnManagementConnectionStatus? TryGetConnectionStatus(VpnPlugInProfile profile)
    {
        try {
            return profile.ConnectionStatus;
        }
        catch (COMException ex) when (ex.HResult == InvalidHandleHResult) {
            return null;
        }
    }

    /// <summary>
    /// Gets the package's profiles Windows holds other than disconnected: the app's client asks before it opens the app
    /// service, and the VPN plug-in before it waits for a connect and before it asks Windows to disconnect.
    /// </summary>
    /// <param name="cancellationToken">
    /// The token to monitor for cancellation requests, which ends a wait for Windows that stalls.
    /// </param>
    /// <returns>
    /// A task whose result is the profiles, among them one whose status went with its connection after it was listed
    /// (<see cref="TryGetConnectionStatus"/>), or <see langword="null"/> where Windows does not say, which it logs.
    /// </returns>
    /// <exception cref="OperationCanceledException"><paramref name="cancellationToken"/> was canceled.</exception>
    public static async Task<VpnPlugInProfile[]?> TryGetLiveProfiles(CancellationToken cancellationToken)
    {
        try {
            var packageFamilyName = Package.Current.Id.FamilyName;
            var profiles = await new VpnManagementAgent().GetProfilesAsync().AsTask(cancellationToken).Vhc();
            return profiles.OfType<VpnPlugInProfile>()
                .Where(x =>
                    string.Equals(x.VpnPluginPackageFamilyName, packageFamilyName, StringComparison.OrdinalIgnoreCase) &&
                    TryGetConnectionStatus(x) != VpnManagementConnectionStatus.Disconnected)
                .ToArray();
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not read the package's VPN profiles from Windows.");
            return null;
        }
    }

    // the agent lists the user's own phonebook's profiles and the package's
    private async Task<VpnPlugInProfile?> FindProfile(VpnManagementAgent agent, CancellationToken cancellationToken)
    {
        var profiles = await agent.GetProfilesAsync().AsTask(cancellationToken).Vhc();
        return profiles.OfType<VpnPlugInProfile>().FirstOrDefault(x =>
            string.Equals(x.ProfileName, _profileName, StringComparison.OrdinalIgnoreCase));
    }

    private async Task<VpnPlugInProfile> GetOrCreateProfile(CancellationToken cancellationToken)
    {
        var agent = new VpnManagementAgent();
        var profile = await FindProfile(agent, cancellationToken).Vhc();

        var packageFamilyName = Package.Current.Id.FamilyName;
        if (profile is not null &&
            profile.ServerUris.Count > 0 &&
            string.Equals(profile.VpnPluginPackageFamilyName, packageFamilyName, StringComparison.OrdinalIgnoreCase))
            return profile;

        if (profile is not null) {
            await agent.DisconnectProfileAsync(profile).AsTask(cancellationToken).Vhc();
            // DeleteProfileAsync fails while Windows is still taking the profile out of the connected
            // state, so the disconnect settles first.
            await WaitForDisconnected(agent, cancellationToken).Vhc();
            // one in the person's own phonebook, an earlier install's, the sandboxed app may not remove
            var status = await agent.DeleteProfileAsync(profile).AsTask(cancellationToken).Vhc();
            if (status != VpnManagementErrorStatus.Ok)
                throw new InvalidOperationException(
                    $"Windows could not remove the VPN profile '{_profileName}' an earlier install left, which the person " +
                    $"may remove in Windows' VPN settings. Status: {status}");
        }

        await AddProfile(agent, packageFamilyName, cancellationToken).Vhc();
        return await FindProfile(agent, cancellationToken).Vhc() ??
               throw new InvalidOperationException("Windows does not list the VPN profile it has just created.");
    }


    // As Microsoft's sample adds a plug-in's: through the agent, into the package's own phonebook, which goes with the
    // package - MSIX runs nothing at an uninstall - and which Windows' VPN settings and quick settings list as they
    // list the person's own (RequireVpnClientAppUI). WMI, which writes the person's own, is refused the sandboxed app.
    // Windows writes the entry split tunneled (IpPrioritizeRemote=0): no default route of its own beside the plug-in's
    // routes.
    private async Task AddProfile(VpnManagementAgent agent, string packageFamilyName, CancellationToken cancellationToken)
    {
        var profile = new VpnPlugInProfile {
            ProfileName = _profileName,
            VpnPluginPackageFamilyName = packageFamilyName,
            RequireVpnClientAppUI = true,
            RememberCredentials = false,
            CustomConfiguration = "<VpnPlugin/>" // XML, as Windows takes it; the plug-in reads nothing of it
        };
        profile.ServerUris.Add(new Uri($"https://{PlaceholderServerAddress}/"));
        var status = await agent.AddProfileFromObjectAsync(profile).AsTask(cancellationToken).Vhc();
        if (status != VpnManagementErrorStatus.Ok)
            throw new InvalidOperationException($"Windows could not add the VPN profile. Status: {status}");
    }

    /// <inheritdoc/>
    /// <remarks>It is the package's app service's client.</remarks>
    public IMessageClient CreateMessageClient() => new WindowsVpnPluginAppServiceClient();

    /// <inheritdoc/>
    /// <remarks>
    /// <see langword="true"/> throws <see cref="NotSupportedException"/>; <see langword="false"/> does nothing.
    /// </remarks>
    public void BindProcessToVpn(bool value)
    {
        if (value)
            throw new NotSupportedException("Binding the app's process to the VPN is not supported by the Windows VPN plug-in.");
    }

    /// <summary>Does nothing: Windows owns the VPN host and the connection's lifetime.</summary>
    public void Dispose()
    {
    }
}
