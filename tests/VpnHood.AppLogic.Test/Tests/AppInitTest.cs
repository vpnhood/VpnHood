using VpnHood.AppLogic.App;
using VpnHood.AppLogic.App.Services.Ads;
using VpnHood.AppLogic.Test.Providers;
using VpnHood.Core.Client.VpnServices.Abstractions.Messaging;
using VpnHood.Test.Device;
using VpnHood.Test.Providers;

namespace VpnHood.AppLogic.Test.Tests;

// What the head's options can get wrong fails the app's start at once, by its own exception, and leaves nothing behind:
// no app registered, no key added.
[TestClass]
[DoNotParallelize] // one test registers the process's one app (VpnHoodApp.Instance)
public class AppInitTest : TestAppBase
{
    // the app owns the device only once it is made: a start that failed leaves it to the caller
    private TestDevice CreateDevice() => new(TestAppHelper, _ => new TestNullVpnAdapter());

    // a plain Exception, which a head could not tell from any other failure
    [TestMethod]
    public void An_ad_item_with_both_country_lists_is_refused_by_name()
    {
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AdProviderItems = [
            new AppAdProviderItem {
                AdProvider = new InternalInAdProvider(),
                ProviderName = "BothLists",
                IncludeCountryCodes = ["US"],
                ExcludeCountryCodes = ["CN"]
            }
        ];

        using var device = CreateDevice();
        var ex = Assert.ThrowsExactly<ArgumentException>(() => VpnHoodApp.Init(device, appOptions));
        StringAssert.Contains(ex.Message, "BothLists");
    }

    // No pause indexed -1 at always on's first retry, long after the start, and one past the longest delay failed
    // that retry's wait. The option is refused before anything of the app is made: no storage folder
    [TestMethod]
    [DataRow(-1)]
    [DataRow(60)]
    public void Always_on_with_no_retry_pause_it_can_wait_is_refused_at_the_start(int pauseDays)
    {
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AlwaysOnOptions.RetryPauses = pauseDays < 0 ? [] : [TimeSpan.FromDays(pauseDays)];

        using var device = CreateDevice();
        Assert.ThrowsExactly<ArgumentException>(() => VpnHoodApp.Init(device, appOptions));
        Assert.IsFalse(Directory.Exists(appOptions.StorageFolderPath), "The start made its storage first.");
    }

    // the keys were read one by one as each was added, so a bad key after a good one failed the start with the good
    // one's profile saved
    [TestMethod]
    public void A_bad_built_in_key_fails_the_start_before_any_key_is_added()
    {
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.AccessKeys = [TestAppHelper.CreateOfflineToken().ToAccessKey(), "not an access key"];

        using var device = CreateDevice();
        Assert.Throws<Exception>(() => VpnHoodApp.Init(device, appOptions));
        Assert.IsFalse(File.Exists(Path.Combine(appOptions.StorageFolderPath, "profiles", "vpn_profiles.json")),
            "The good key's profile was saved.");
    }

    // the app registered itself before the rest of its making, which could fail, and stayed registered, so every
    // later start in the process failed as one already made
    [TestMethod]
    public async Task A_failed_start_leaves_no_app_registered()
    {
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.IsSingleton = true;
        appOptions.AccessKeys = ["not an access key"];
        using (var device = CreateDevice())
            Assert.Throws<Exception>(() => VpnHoodApp.Init(device, appOptions));
        Assert.IsFalse(VpnHoodApp.IsInit, "A start that failed left its app registered.");

        // the head's next try, with its options put right, starts
        appOptions.AccessKeys = [];
        await using var app = VpnHoodApp.Init(CreateDevice(), appOptions);
        Assert.AreSame(app, VpnHoodApp.Instance);
    }

    // The app took the head's providers before the start's guard that lets the next start in, so a list of them that
    // could not be read failed the start with the guard still taken, and every later start was refused as under way
    // The app's state file it could not read was taken for none without a word, so a revoke and the time a person's
    // connect ended it were forgotten unseen: the failed read is logged, with its reason
    [TestMethod]
    public async Task An_unreadable_state_file_is_logged()
    {
        var logCapture = TestLogCapture.Instance; // in the log before the read
        var appOptions = TestAppHelper.CreateAppOptions();
        var stateFilePath = Path.Combine(appOptions.Storage.FolderPath, "state.json");
        Directory.CreateDirectory(appOptions.Storage.FolderPath);
        await File.WriteAllTextAsync(stateFilePath, "{ \"IsVpnServiceRevoked\":", TestCt);

        await using var app = TestAppHelper.CreateClientApp(appOptions);
        _ = app.State;
        Assert.IsTrue(logCapture.GetErrors().Any(x =>
                x.StartsWith("Could not read json file.", StringComparison.Ordinal) &&
                x.Contains(stateFilePath, StringComparison.Ordinal)),
            "The unreadable state file went unlogged.");
    }

    [TestMethod]
    public async Task A_failed_provider_read_does_not_block_the_next_start()
    {
        var appOptions = TestAppHelper.CreateAppOptions();
        appOptions.IsSingleton = true;
        appOptions.AdProviderItems = new ThrowingReadOnlyList<AppAdProviderItem>();
        using (var device = CreateDevice())
            Assert.Throws<InvalidOperationException>(() => VpnHoodApp.Init(device, appOptions));

        // the head's next try, with its options put right, starts
        appOptions.AdProviderItems = [];
        await using var app = VpnHoodApp.Init(CreateDevice(), appOptions);
        Assert.AreSame(app, VpnHoodApp.Instance);
    }

    // The service manager was made before the rest of the app, which could still fail, and nothing closed it then: its
    // refresh ran on beside the head's next start. Here the device's data folder fails at its second read, which the
    // code before made after the manager was made; it now comes before the manager is
    [TestMethod]
    public void A_failed_start_leaves_no_service_manager_running()
    {
        var dataFolderReadCount = 0;
        var messageClients = new List<TrackedMessageClient>();
        using var device = new TestDevice(TestAppHelper, _ => new TestNullVpnAdapter()) {
            FolderRead = name => {
                if (name == nameof(TestDevice.VpnServiceDataFolder) && ++dataFolderReadCount == 2)
                    throw new IOException("The device's folder could not be read.");
            },
            MessageClientFactory = () => CreateMessageClient(messageClients)
        };

        Assert.ThrowsExactly<IOException>(() => VpnHoodApp.Init(device, TestAppHelper.CreateAppOptions()));
        Assert.IsTrue(messageClients.All(x => x.IsDisposed), "The failed start left its service manager running.");
    }

    // what fails once the service manager is made, to the app's registration, closes it: here a folder read once the
    // manager has its channel, which the manager's own making made too
    [TestMethod]
    public void A_start_that_fails_after_its_service_manager_closes_it()
    {
        var messageClients = new List<TrackedMessageClient>();
        using var device = new TestDevice(TestAppHelper, _ => new TestNullVpnAdapter()) {
            FolderRead = _ => {
                if (messageClients.Count > 0)
                    throw new IOException("The device's folder could not be read.");
            },
            MessageClientFactory = () => CreateMessageClient(messageClients)
        };

        Assert.ThrowsExactly<IOException>(() => VpnHoodApp.Init(device, TestAppHelper.CreateAppOptions()));
        Assert.HasCount(1, messageClients, "The start failed before its service manager was made.");
        Assert.IsTrue(messageClients[0].IsDisposed, "The failed start left its service manager running.");
    }

    private static TrackedMessageClient CreateMessageClient(List<TrackedMessageClient> messageClients)
    {
        var messageClient = new TrackedMessageClient();
        messageClients.Add(messageClient);
        return messageClient;
    }

    // a service manager's channel to the service, which the manager's close closes; nothing is asked over it here
    private sealed class TrackedMessageClient : IMessageClient
    {
        public bool IsDisposed { get; private set; }

        public Task<Memory<byte>> SendAsync(Memory<byte> request, CancellationToken cancellationToken) =>
            Task.FromException<Memory<byte>>(new NotSupportedException());

        public void Dispose() => IsDisposed = true;
    }
}
