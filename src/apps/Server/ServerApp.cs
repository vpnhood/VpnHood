using System.CommandLine;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using Ga4.Trackers;
using Ga4.Trackers.Ga4Tags;
using Microsoft.Extensions.Logging;
using VpnHood.Core.Server.Platforms.Linux;
using VpnHood.Core.Server.Platforms.Win;
using VpnHood.Core.Server.NatMappings;
using VpnHood.Core.Common;
using VpnHood.Core.Common.Exceptions;
using VpnHood.Net.Quic.MsQuic;
using VpnHood.Core.Server;
using VpnHood.Core.Server.Access.Managers;
using VpnHood.Core.Server.Access.Managers.FileAccessManagers;
using VpnHood.Core.Server.Access.Managers.HttpAccessManagers;
using VpnHood.Core.Server.OsConfiguration;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;
using VpnHood.Core.Tunneling;
using VpnHood.Net.VpnAdapters.Abstractions;
using VpnHood.Net.VpnAdapters.LinuxTun;
using VpnHood.Net.VpnAdapters.WinTun;
using VpnHood.Core.Common.Configuration;

namespace VpnHood.App.Server;

public class ServerApp : IDisposable
{
    private const string FileNamePublish = "publish.json";
    private const string FileNameAppCommand = "appcommand";
    private const string FolderNameStorage = "storage";
    private const string FolderNameInternal = "internal";
    private const string EnvNameAppSettings = "VH_APPSETTINGS";
    private const string EnvNameLauncherName = "VH_LAUNCHER_NAME";
    private const string LinuxTunDevicePath = "/dev/net/tun";

    // the server's graceful close, within the 30 s that the stop command and Docker give, keeping 5 s for its quick
    // close and the adapter's release
    private static readonly TimeSpan ServerDisposeTimeout = TimeSpan.FromSeconds(25);
    private readonly ITracker _tracker;
    private IAccessManager? _accessManager; // made at its first use (GetAccessManager)
    private readonly CommandListener _commandListener;
    private readonly CancellationTokenSource _stopCts = new(); // never disposed: a late stop must not hit a disposed source
    // ReSharper disable once NotAccessedField.Local
    private IReadOnlyList<PosixSignalRegistration> _signalRegistrations = []; // held for the process's life: a collected one unregisters
    private VpnHoodServer? _vpnHoodServer;
    private IVpnAdapter? _vpnAdapter;
    private NatMappingWatcher? _natMappingWatcher;
    private FileStream? _lockStream;
    private ServerLog? _serverLog;
    private bool _disposed;
    private readonly string? _downloadsPath;
    private readonly string _appSettingsSource;

    public static string AppName => "VpnHoodServer";
    public static string AppId => "com.vpnhood.server";
    public static string AppFolderPath =>
        Path.GetDirectoryName(typeof(ServerApp).Assembly.Location) ??
        throw new Exception($"Could not acquire {nameof(AppFolderPath)}.");

    public AppSettings AppSettings { get; }
    public static string StoragePath => Directory.GetCurrentDirectory();
    public string InternalStoragePath { get; }

    private ServerApp(string storagePath, AppSettings appSettings, string appSettingsSource, Guid serverId)
    {
        InternalStoragePath = Path.Combine(storagePath, FolderNameInternal);
        AppSettings = appSettings;
        _appSettingsSource = appSettingsSource;

        // set downloads path for diagnose
        _downloadsPath = AppSettings.DownloadsPath ?? Path.Combine(storagePath, "downloads");
        if (!string.IsNullOrWhiteSpace(_downloadsPath))
            Directory.CreateDirectory(_downloadsPath);

        // Init File Logger before starting server
        VhLogger.MinLogLevel = AppSettings.LogLevel;

        //create command Listener
        _commandListener = new CommandListener(Path.Combine(storagePath, FileNameAppCommand));
        _commandListener.CommandReceived += CommandListener_CommandReceived;

        // tracker
        _tracker = new Ga4TagTracker {
            // ReSharper disable once StringLiteralTypo
            MeasurementId = "G-9SWLGEX6BT",
            SessionCount = 1,
            ClientId = serverId.ToString(),
            SessionId = Guid.NewGuid().ToString(),
            IsEnabled = AppSettings.AllowAnonymousTracker,
            UserProperties = new Dictionary<string, object> {
                { "server_version", VpnHoodServer.ServerVersion },
                { "access_manager", AppSettings.HttpAccessManager != null ? nameof(HttpAccessManager) : nameof(FileAccessManager) }
            }
        };
    }

    /// <summary>
    /// Makes the server's app: its storage folders, then its settings and its ID, read from that storage.
    /// </summary>
    /// <param name="cancellationToken">The token to monitor for cancellation requests.</param>
    /// <returns>A task whose result is the app.</returns>
    /// <exception cref="InvalidDataException">The settings could not be read.</exception>
    public static async Task<ServerApp> Create(CancellationToken cancellationToken)
    {
        // An installed server runs from <install>/bin/<version>, its install's publish.json and storage
        // two folders up; any other run, a debugger's say, keeps its storage in the working folder.
        var installFolderPath = Path.GetDirectoryName(Path.GetDirectoryName(AppFolderPath));
        var storagePath = installFolderPath != null && File.Exists(Path.Combine(installFolderPath, FileNamePublish))
            ? Path.Combine(installFolderPath, FolderNameStorage)
            : Path.Combine(Directory.GetCurrentDirectory(), FolderNameStorage);
        Directory.CreateDirectory(storagePath);
        Directory.SetCurrentDirectory(storagePath);

        // internal folder
        var internalStoragePath = Path.Combine(storagePath, FolderNameInternal);
        Directory.CreateDirectory(internalStoragePath);

        var (appSettings, appSettingsSource) = await LoadAppSettings(cancellationToken).Vhc();
        var serverId = await GetServerId(Path.Combine(internalStoragePath, "server-id"), cancellationToken).Vhc();
        return new ServerApp(storagePath, appSettings, appSettingsSource, serverId);
    }

    // VH_APPSETTINGS, when set, replaces the settings file whole: a Docker-only service has no installer
    // to write one. Malformed, it fails the start, as a malformed file does. The source goes to the log,
    // since a file beside a set variable is ignored.
    private static async Task<(AppSettings AppSettings, string Source)> LoadAppSettings(
        CancellationToken cancellationToken)
    {
        var appSettingsJson = Environment.GetEnvironmentVariable(EnvNameAppSettings);
        if (!string.IsNullOrWhiteSpace(appSettingsJson)) {
            try {
                return (JsonUtils.Deserialize<AppSettings>(appSettingsJson), EnvNameAppSettings);
            }
            catch (Exception ex) {
                throw new InvalidDataException($"{EnvNameAppSettings} holds no valid settings. {ex.Message}", ex);
            }
        }

        var appSettingsFilePath = Path.Combine(StoragePath, "appsettings.debug.json");
        if (!File.Exists(appSettingsFilePath)) appSettingsFilePath = Path.Combine(StoragePath, "appsettings.json");
        if (!File.Exists(appSettingsFilePath)) appSettingsFilePath = Path.Combine(AppFolderPath, "appsettings.json");
        if (!File.Exists(appSettingsFilePath))
            return (new AppSettings(), "the defaults");

        var appSettingsFileJson = await File.ReadAllTextAsync(appSettingsFilePath, cancellationToken).Vhc();
        try {
            return (JsonUtils.Deserialize<AppSettings>(appSettingsFileJson), appSettingsFilePath);
        }
        catch (Exception ex) {
            throw new InvalidDataException($"{appSettingsFilePath} holds no valid settings. {ex.Message}", ex);
        }
    }

    // What a person types to run this server's commands: the launcher that started it, which the
    // install keeps two folders up (/opt/VpnHoodServer/vhserver, a container's /app/vhserver), whatever
    // the version; else this executable.
    private static string CommandName =>
        Environment.GetEnvironmentVariable(EnvNameLauncherName) is { Length: > 0 } launcherName &&
        Path.GetDirectoryName(Path.GetDirectoryName(AppFolderPath)) is { } installFolderPath
            ? Path.Combine(installFolderPath, launcherName)
            : Environment.ProcessPath ?? AppName;

    // the server's anonymous ID, made at its first run; written whole, so a cut write leaves none rather than a part
    private static async Task<Guid> GetServerId(string serverIdFile, CancellationToken cancellationToken)
    {
        if (File.Exists(serverIdFile) &&
            Guid.TryParse(await File.ReadAllTextAsync(serverIdFile, cancellationToken).Vhc(), out var serverId))
            return serverId;

        serverId = Guid.NewGuid();
        await FileUtils.WriteAllTextAtomicAsync(serverIdFile, serverId.ToString(), cancellationToken).Vhc();
        return serverId;
    }

    // The access manager is made at its first use, since its making logs: at start after the log exists, so its lines
    // are in the log; by a token command, on the terminal. One command runs per process, so one use makes it
    private async Task<IAccessManager> GetAccessManager(CancellationToken cancellationToken)
    {
        if (_accessManager != null)
            return _accessManager;

        _accessManager = AppSettings.HttpAccessManager != null
            ? CreateHttpAccessManager(AppSettings.HttpAccessManager)
            : await CreateFileAccessManager(StoragePath, AppSettings.FileAccessManager, cancellationToken).Vhc();

        return _accessManager;
    }

    private static async Task<FileAccessManager> CreateFileAccessManager(string storageFolderPath,
        FileAccessManagerOptions? options, CancellationToken cancellationToken)
    {
        options ??= new FileAccessManagerOptions();
        options.PublicEndPoints ??= await GetDefaultPublicEndPoints(options.TcpEndPointsValue, cancellationToken).Vhc();

        var accessManagerFolder = Path.Combine(storageFolderPath, "access");
        VhLogger.Instance.LogInformation("Using FileAccessManager. AccessFolder: {AccessManagerFolder}",
            accessManagerFolder);
        var ret = await FileAccessManager.Create(accessManagerFolder, options, cancellationToken).Vhc();
        return ret;
    }

    private static async Task<IPEndPoint[]> GetDefaultPublicEndPoints(IEnumerable<IPEndPoint> tcpEndPoints,
        CancellationToken cancellationToken)
    {
        var publicIps = await IPAddressUtil.GetPublicIpAddresses(cancellationToken).Vhc();
        var defaultPublicEps = new List<IPEndPoint>();
        var allListenerPorts = tcpEndPoints
            .Select(x => x.Port)
            .Distinct();

        foreach (var port in allListenerPorts)
            defaultPublicEps.AddRange(publicIps.Select(x => new IPEndPoint(x, port)));

        return [.. defaultPublicEps];
    }

    private static HttpAccessManager CreateHttpAccessManager(HttpAccessManagerOptions options)
    {
        VhLogger.Instance.LogInformation("Initializing HttpAccessManager. BaseUrl: {BaseUrl}", options.BaseUrl);
        // the status calls take turns over the address families, so the access manager sees a changed IP
        var httpClient = new HttpClient(new StatusAddressFamilyHandler(
            [AddressFamily.InterNetwork, AddressFamily.InterNetworkV6]));
        var httpAccessManager = new HttpAccessManager(httpClient, options) {
            Logger = VhLogger.Instance,
            LoggerEventId = GeneralEventId.AccessManager
        };
        return httpAccessManager;
    }

    private void CommandListener_CommandReceived(object? sender, CommandReceivedEventArgs e)
    {
        if (VhUtils.IsNullOrEmpty(e.Arguments))
            return;

        // it only cancels: the running start command then stops the server, as on a signal
        if (e.Arguments[0] == "stop") {
            VhLogger.Instance.LogInformation("I have received the stop command!");
            _stopCts.TryCancel();
        }

        if (e.Arguments[0] == "gc") {
            VhLogger.Instance.LogInformation("I have received the gc command!");
            VhLogger.Instance.LogInformation(
                "[GC] Before: TotalMemory: {TotalMemory}, TotalAllocatedBytes: {TotalAllocatedBytes}",
                VhUtils.FormatBytes(GC.GetTotalMemory(forceFullCollection: false)),
                VhUtils.FormatBytes(GC.GetTotalAllocatedBytes()));

            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);

            VhLogger.Instance.LogInformation(
                "[GC] After: TotalMemory: {TotalMemory}, TotalAllocatedBytes: {TotalAllocatedBytes}",
                VhUtils.FormatBytes(GC.GetTotalMemory(forceFullCollection: false)),
                VhUtils.FormatBytes(GC.GetTotalAllocatedBytes()));

            // Report session manager
            _vpnHoodServer?.SessionManager.Report();
        }
    }

    private Command CreateGcCommand()
    {
        var command = new Command("gc", "Run Garbage Collector for debugging purpose.") {
            Hidden = true
        };

        command.SetAction(async (_, cancellationToken) => {
            Console.WriteLine("Sending GC request...");
            await _commandListener.SendCommand("gc", cancellationToken).Vhc();
        });
        return command;
    }

    private Command CreateStopCommand()
    {
        var command = new Command("stop",
            "Stop all instances of VpnHoodServer that running from this folder");
        command.SetAction(async (_, cancellationToken) => {
            Console.WriteLine("Sending stop server request...");
            await _commandListener.SendCommand("stop", cancellationToken).Vhc();

            // Returns once the server has exited, as systemd expects of ExecStop: right after it,
            // systemd signals every process left in the unit, the cleanup's ip and iptables too.
            if (!await WaitForInstanceExit(TimeSpan.FromSeconds(30), cancellationToken).Vhc()) {
                await Console.Error.WriteLineAsync("The server has not stopped within 30 seconds.".AsMemory(), cancellationToken).Vhc();
                return 1;
            }

            Console.WriteLine("The server has stopped.");
            return 0;
        });
        return command;
    }

    // the running start command holds the instance lock until its process ends
    private async Task<bool> WaitForInstanceExit(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true) {
            try {
                await File.OpenWrite(LockFilePath).DisposeAsync().Vhc();
                return true;
            }
            catch (IOException) when (DateTime.UtcNow < deadline) {
                // A starting server's listener clears the command file before it listens, so a stop
                // written in its first moments is sent again. No clock decides: a file a previous
                // run left is never taken for a new stop.
                if (!File.Exists(_commandListener.CommandFilePath))
                    await _commandListener.SendCommand("stop", cancellationToken).Vhc();

                await Task.Delay(TimeSpan.FromMilliseconds(100), cancellationToken).Vhc();
            }
            catch (IOException) {
                return false;
            }
        }
    }

    private Command CreateStartCommand()
    {
        var command = new Command("start", "Run the server (default command)");
        command.SetAction(async (_, cancellationToken) => {

            // A signal - SIGTERM, Ctrl+C, a terminal's hang-up - stops the server as the stop command
            // does, and the process ends once it has stopped. The parser handles no signal (Start).
            _signalRegistrations = [
                PosixSignalRegistration.Create(PosixSignal.SIGTERM, OnSignal),
                PosixSignalRegistration.Create(PosixSignal.SIGINT, OnSignal),
                PosixSignalRegistration.Create(PosixSignal.SIGHUP, OnSignal)
            ];

            // LogAnonymizer is on by default
            VhLogger.IsAnonymousMode = AppSettings.ServerConfig?.LogAnonymizerValue ?? true;

            // find listener port
            if (await IsAnotherInstanceRunning(cancellationToken).Vhc())
                throw new AnotherInstanceIsRunningException();

            // initialize logger
            _serverLog = ServerLog.Start(StoragePath, AppFolderPath);
            VhLogger.Instance.LogInformation("Settings from {AppSettingsSource}", _appSettingsSource);

            // from here a stop command ends the start-up too; only the lock's holder may listen, since
            // starting to listen clears the command file
            _commandListener.Start();

            try {
                await RunServer(cancellationToken).Vhc();
            }
            catch (Exception ex) {
                // the parser reports it on stderr, which an installed service keeps in no log file: a Linux
                // unit sends it to the system journal, a Windows task nowhere
                VhLogger.Instance.LogError(ex, "The server could not start.");
                throw;
            }
        });

        return command;
    }

    // the signal is held, so the process stays until the start command has stopped the server
    private void OnSignal(PosixSignalContext context)
    {
        context.Cancel = true;
        VhLogger.Instance.LogInformation("I have received the {Signal} signal!", context.Signal);
        _stopCts.TryCancel();
    }

    // A signal or the stop command cancels _stopCts, which ends the server here, the only place that
    // disposes it, and then its adapter; so does the caller's cancel.
    private async Task RunServer(CancellationToken cancellationToken)
    {
        using var stopCts = CancellationTokenSource.CreateLinkedTokenSource(_stopCts.Token, cancellationToken);
        var stopToken = stopCts.Token;

        // the server reads its machine itself; its OS's settings it changes only through a provider it is given
        IOsConfigurationProvider? osConfigurationProvider = RuntimeInformation.IsOSPlatform(OSPlatform.Linux)
            ? new LinuxOsConfigurationProvider()
            : null;

        // run server
        var virtualIpNetworkV4 = ServerTransportDefaults.VirtualIpNetworkV4;
        var virtualIpNetworkV6 = ServerTransportDefaults.VirtualIpNetworkV6;
        try {
            // the access manager's first use, now that the log exists
            var accessManager = await GetAccessManager(stopToken).Vhc();
            if (accessManager is FileAccessManager fileAccessManager &&
                await fileAccessManager.AccessTokenService.GetTotalCount().Vhc() == 0)
                VhLogger.Instance.LogWarning(
                    "There is no token in the store! Use the following command to create one:\n {Command} gen -?",
                    CommandName);

            // a stop that came before: no adapter to build and tear down again
            stopToken.ThrowIfCancellationRequested();
            _vpnAdapter = await CreateTunProvider(virtualIpNetworkV4, virtualIpNetworkV6, stopToken).Vhc();
            _natMappingWatcher = _vpnAdapter != null
                ? CreateNatMappingWatcher(_vpnAdapter, virtualIpNetworkV4, virtualIpNetworkV6)
                : null;
            var server = new VpnHoodServer(accessManager, new ServerOptions {
                Tracker = _tracker,
                VpnAdapter = _vpnAdapter,
                NatMappingWatcher = _natMappingWatcher,
                OsConfigurationProvider = osConfigurationProvider,
                QuicServer = MsQuicServer.IsSupported ? new MsQuicServer() : null,
                StoragePath = InternalStoragePath,
                Config = AppSettings.ServerConfig,
                DownloadsPath = _downloadsPath,
                VirtualIpNetworkV4 = virtualIpNetworkV4,
                VirtualIpNetworkV6 = virtualIpNetworkV6
            });
            _vpnHoodServer = server;

            try {
                await server.Start(stopToken).Vhc();
                await Task.Delay(Timeout.Infinite, stopToken).Vhc(); // the server never disposes itself
            }
            finally {
                await DisposeServer(server).Vhc();
            }
        }
        catch (OperationCanceledException) when (stopToken.IsCancellationRequested) {
            // a stop or a signal, at any point: not a failure
        }
        finally {
            _natMappingWatcher?.Dispose();

            // nothing else removes the tun and its NAT and forwarding rules, and no finalizer runs at exit
            if (_vpnAdapter is { } vpnAdapter)
                await VhInvoker.TryInvokeAsync("close the VPN adapter", LogLevel.Error, vpnAdapter.DisposeAsync).Vhc();
        }
    }

    // The graceful close up to its deadline, then the quick one for what it left, if it missed it or failed. Logged
    // rather than thrown: a failed disposal must not hide a start-up failure, nor skip the adapter
    private static async Task DisposeServer(VpnHoodServer server)
    {
        try {
            await server.DisposeAsync().AsTask().WaitAsync(ServerDisposeTimeout).Vhc();
            return;
        }
        catch (TimeoutException) {
            VhLogger.Instance.LogWarning("The server has not stopped in {Timeout}; stopping it at once.",
                ServerDisposeTimeout);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Could not stop the server cleanly.");
        }

        // ReSharper disable once MethodHasAsyncOverload
        server.Dispose();
    }

    private string LockFilePath => Path.Combine(InternalStoragePath, "server.lock");

    // The open is the lock, which has no async form; the time written into it has
    private async Task<bool> IsAnotherInstanceRunning(CancellationToken cancellationToken)
    {
        try {
            _lockStream = File.OpenWrite(LockFilePath);
            await using var stream = new StreamWriter(_lockStream, leaveOpen: true);
            await stream.WriteLineAsync(DateTime.UtcNow.ToString().AsMemory(), cancellationToken).Vhc();
            return false;
        }
        catch (IOException) {
            return true;
        }
    }

    // Forwarding only where there is no adapter to have: neither Linux nor Windows, a Linux without a TUN
    // device, or a failure, such as a host without IPv6, whose probe the constructor runs, or a Windows
    // without WinNAT. A stop is passed on, not taken for a failure.
    private static async Task<IVpnAdapter?> CreateTunProvider(IpNetwork virtualIpNetworkV4,
        IpNetwork virtualIpNetworkV6, CancellationToken cancellationToken)
    {
        try {
            var vpnAdapter = CreateVpnAdapter();
            if (vpnAdapter == null)
                return null;

            try {
                VhLogger.Instance.LogInformation("Starting VpnAdapter...");
                await vpnAdapter.Start(new VpnAdapterOptions {
                    SessionName = "VpnHoodServer",
                    Mtu = TransportDefaults.MtuServer,
                    UseNat = true,
                    VirtualIpNetworkV4 = virtualIpNetworkV4,
                    VirtualIpNetworkV6 = virtualIpNetworkV6
                }, cancellationToken).Vhc();
                return vpnAdapter;
            }
            catch {
                // a half-made adapter would stay subscribed to address changes and restart itself
                await VhInvoker.TryInvokeAsync("close the VPN adapter of a failed start", LogLevel.Error,
                    vpnAdapter.DisposeAsync).Vhc();
                throw;
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) {
            throw;
        }
        catch (Exception ex) {
            VhLogger.Instance.LogError(ex, "Failed to create the VpnAdapter. Apps will use TCP forwarding.");
            return null;
        }
    }

    // The source port the adapter's NAT gives each connection, for the track log: Linux's NAT translates both IP
    // versions, WinNAT IPv4 alone
    private static NatMappingWatcher? CreateNatMappingWatcher(IVpnAdapter vpnAdapter, IpNetwork virtualIpNetworkV4,
        IpNetwork virtualIpNetworkV6)
    {
        if (vpnAdapter is LinuxTunVpnAdapter)
            return new LinuxNatMappingWatcher([virtualIpNetworkV4, virtualIpNetworkV6]);

        if (OperatingSystem.IsWindows() && vpnAdapter is WinTunVpnAdapter)
            return new WindowsNatMappingWatcher($"{AppName}NatWatch", [virtualIpNetworkV4]);

        return null;
    }

    // AutoRestart: an address change restarts the adapter, and a restart whose start fails would leave it
    // down for good, the server offering no TCP packets meanwhile; so the adapter retries by itself.
    private static IVpnAdapter? CreateVpnAdapter()
    {
        if (RuntimeInformation.IsOSPlatform(OSPlatform.Linux)) {
            // A container has no TUN device unless it is given one, so the Docker server forwards everything itself:
            // said once, as what it is, rather than as the adapter's failure to find an interface.
            if (!File.Exists(LinuxTunDevicePath)) {
                VhLogger.Instance.LogWarning("There is no TUN device ({TunDevicePath}), so apps will use TCP forwarding.",
                    LinuxTunDevicePath);
                return null;
            }

            return new LinuxTunVpnAdapter(new LinuxVpnAdapterSettings {
                AdapterName = AppName,
                AppId = AppId,
                Blocking = false,
                AutoRestart = true
            });
        }

        if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            return new WinTunVpnAdapter(new WinTunVpnAdapterSettings {
                AdapterName = AppName,
                AppId = AppId,
                Blocking = false,
                AutoRestart = true,
                AutoMetric = false // as on Linux: the server routes nothing through its adapter
            });

        return null;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        // the signal registrations stay to the process's end, so a late signal is still held
        _serverLog?.Dispose();
    }

    public async Task<int> Start(string[] args, CancellationToken cancellationToken)
    {
        // replace "/?"
        for (var i = 0; i < args.Length; i++)
            if (args[i] == "/?" || args[i] == "-?")
                args[i] = "--help";

        // handle --version and exit
        if (args.Any(arg => arg.Equals("--version", StringComparison.OrdinalIgnoreCase))) {
            Console.WriteLine("Version:");
            Console.WriteLine(VpnHoodServer.ServerVersion.ToString(3));
            return 0;
        }

        // set default
        if (args.Length == 0) args = ["start"];
        var startCommand = CreateStartCommand();
        var rootCommand = new RootCommand($"VpnHood! SERVER v{VpnHoodServer.ServerVersion.ToString(3)}") {
            startCommand,
            CreateStopCommand(),
            CreateGcCommand()
        };

        if (AppSettings.HttpAccessManager == null)
            new FileAccessManagerCommand(async cancellationToken =>
                    await GetAccessManager(cancellationToken).Vhc() as FileAccessManager ??
                    throw new InvalidOperationException("The access manager is not a FileAccessManager."))
                .AddCommands(rootCommand);

        // start logs by NLog.config (ServerLog); any other command logs to the terminal, so the
        // person running it sees what its access manager finds. One command per process, never both.
        var parseResult = rootCommand.Parse(args);
        if (parseResult.CommandResult.Command != startCommand)
            VhLogger.AddProvider(new ConsoleLoggerProvider());

        // No signal handling by the parser: its handler can cancel a source it has just disposed when a
        // signal lands as a command ends, which crashes the process. start holds its own signals (its
        // action); a signal ends any other command at once.
        var invocationConfiguration = new InvocationConfiguration { ProcessTerminationTimeout = null };
        return await parseResult.InvokeAsync(invocationConfiguration, cancellationToken).Vhc();
    }
}