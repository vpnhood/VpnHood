using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.App.Utils;
using VpnHood.Net.Toolkit.Assets;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Utils;
using System.Reflection;

namespace VpnHood.AppLogic.App.WebHosting;

// Everything the app knows about its web hosts: which two exist, what each is told, when they come up
// by themselves, and what happens when the answer changes under a running app. The app keeps two
// properties that forward here, because a head holds the app and asks it for a host - it does not hold
// this. Null everywhere when the head handed in no factory: such a head serves no page at all.
//
// Two hosts, one implementation bound differently. Each is built the first time anything asks for it
// and owned from then on. Under a lock, and in named fields rather than the compiler's: a caller
// asks from its own thread while the API answers on another, one host built twice would leave the
// loser bound and unreachable, and Dispose reads the fields - building a host in order to dispose it
// would be absurd on a head that never opened one.
//
// A box with no screen, as a router, keeps its remote host on (isRemoteAccessKept, AppOptions.IsRemoteAccessKept):
// always on as the developer's door is, but behind a password the person sets, kept in the app's storage, in place of
// a pairing nobody could scan.
internal class AppWebHostManager(VpnHoodApp app, IAppWebHostFactory? factory, IAssetProvider? webRoot,
    int? webHostPort, bool isRemoteAccessKept) : IDisposable
{
    private readonly Lock _lock = new();
    private IAppWebHost? _local;
    private IAppWebHost? _remote;
    private bool _remoteIsDeveloperAccess;

    // A box with no screen's, made with the app, as its state says whether one is set; none on a head with no web host
    public RemoteAccessPassword? Password { get; } = isRemoteAccessKept && factory != null
        ? new RemoteAccessPassword(RemoteAccessPassword.GetPath(app.StorageFolderPath))
        : null;

    // What each host is told differs, so each says it here rather than the host inferring it. The local
    // one is never up by itself: whatever loads from it starts it - the desktop window, a web view - and
    // a head that shows a native UI never opens it, which spares that app the listener at every start.
    public IAppWebHost? Local {
        get {
            lock (_lock)
                return _local ??= factory?.CreateLocal(new WebHostCreateParams {
                    Api = app.Api,
                    WebRoot = WebRoot,
                    UiAssetProvider = app.UiAssetProvider,
                    AppName = app.Descriptor.AppName,
                    LogoAssetPath = app.Descriptor.LogoAssetPath,
                    UiTheme = app.Descriptor.UiTheme,
                    WebHostPort = WebHostPort,
                    IsAlwaysOn = false,
                    IsTokenRequired = !app.Descriptor.IsDebugMode // a debug build keeps its open door here too
                });
        }
    }

    public IAppWebHost? Remote {
        get {
            lock (_lock) {
                if (_remote != null)
                    return _remote;

                // remembered, not re-read: what this host was told is what ApplySettings compares
                _remoteIsDeveloperAccess = IsDeveloperRemoteAccess;
                return _remote = factory?.CreateRemote(new WebHostCreateParams {
                    Api = app.Api,
                    WebRoot = WebRoot,
                    UiAssetProvider = app.UiAssetProvider,
                    AppName = app.Descriptor.AppName,
                    LogoAssetPath = app.Descriptor.LogoAssetPath,
                    UiTheme = app.Descriptor.UiTheme,
                    WebHostPort = WebHostPort,
                    IsAlwaysOn = _remoteIsDeveloperAccess || isRemoteAccessKept, // otherwise a pairing screen holds it
                    IsTokenRequired = !_remoteIsDeveloperAccess,
                    Password = Password,
                    PasswordResetCommand = Password == null ? null : GetPasswordResetCommand()
                });
            }
        }
    }

    private static string? GetPasswordResetCommand()
    {
        var commandName = Assembly.GetEntryAssembly()?.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(x => x.Key == "VhAppCommandName")?.Value;
        return string.IsNullOrWhiteSpace(commandName) ? null : $"{commandName} remote-access reset-password";
    }

    // The page both hosts serve, which the head chose (AppOptions.WebRootZipAsset). A head that names a web
    // host and no page has forgotten half of it, and says so here rather than on the first request.
    private IAssetProvider WebRoot => webRoot ?? throw new InvalidOperationException(
        $"The head has set {nameof(AppOptions)}.{nameof(AppOptions.WebHostFactory)} but no " +
        $"{nameof(AppOptions.WebRootZipAsset)}: a web host has no page to serve.");

    // The head's port, or the default AppOptions.WebHostPort promises when it names none.
    private int WebHostPort => webHostPort ?? (app.Descriptor.IsDebugMode ? 9091 : 9090);

    // The developer's open door: remote access comes up without a screen and asks for no pairing, so a
    // UI developer can reach a device from their own machine. A host keeps what it was told when it was
    // built, so ApplySettings replaces it when this answer changes under a running app. Never on a box with
    // no screen: its password stays, as the page says a password is set.
    private bool IsDeveloperRemoteAccess =>
        !isRemoteAccessKept && (app.Descriptor.IsDebugMode || app.HasDebugCommand(DebugCommands.RemoteAccess));

    // The developer's open door is meant to be up without anyone asking for it, and on a head that shows
    // a native UI nobody ever will; so is a box's with no screen. Only those: any other host waits for whatever needs it.
    public async Task StartAlwaysOn(CancellationToken cancellationToken)
    {
        if ((IsDeveloperRemoteAccess || isRemoteAccessKept) && Remote?.IsAlwaysOn == true)
            await VhInvoker.TryInvokeAsync("open the remote access listeners for always-on", LogLevel.Warning,
                () => Remote.EnsureStarted(cancellationToken)).Vhc();
    }

    // The remote-access command is typed into the running app's UI, so the door opens - or shuts -
    // there and then, without a restart nobody would guess was needed. The host is not reconfigured but
    // replaced: a device paired under the old rules loses its token and its connection, which is what
    // switching the open door is. Whether the replacement comes up at all is the host's own answer, as
    // at startup: for a door that just shut, this ends with no listener.
    //
    // Called on every settings save and judged against what the standing host was built with rather
    // than against the settings that were last written, since those are the very same object until the
    // first save of the run. The local host is not in it: nothing it is told can change.
    public void ApplySettings()
    {
        lock (_lock) {
            // no host is built here: nothing wanted one yet, and whatever asks first reads the command
            if (_remote == null || _remoteIsDeveloperAccess == IsDeveloperRemoteAccess)
                return;

            _remote.Dispose();
            _remote = null;
        }

        if (Remote?.IsAlwaysOn == true)
            _ = VhInvoker.TryInvokeAsync("open the remote access listeners for always-on", LogLevel.Warning,
                () => Remote.EnsureStarted(CancellationToken.None));
    }

    public void Dispose()
    {
        // the fields, not the properties: disposing must not build a host
        _local?.Dispose();
        _remote?.Dispose();
    }
}
