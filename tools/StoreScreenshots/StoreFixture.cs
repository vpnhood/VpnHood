using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;
using VpnHood.AppLogic.Api.App;
using VpnHood.AppLogic.Api.Device;
using VpnHood.AppLogic.Api.Premium;
using VpnHood.AppLogic.Api.Proxies;
using VpnHood.AppLogic.Api.SplitTunneling;

namespace VpnHood.App.StoreScreenshots;

// fixture.json, read as the app's API would answer it: the whole document is
// the AppInfo that Configure returns (descriptor, state, settings, profiles, languages),
// installedApps beside it is what GetInstalledApps returns, and proxyEndPoints, where a patch
// gives one, what the proxy list holds.
//
// The fixture was recorded from an older client, and the contract has grown since: a member the
// API now requires and the fixture does not carry is filled here with the value a plain CLIENT
// build has - and every fill is reported, so the drift is visible and the fixture gets re-recorded
// rather than quietly rendered with stand-ins forever.
internal sealed class StoreFixture
{
    public required AppInfo Info { get; init; }
    public required IReadOnlyList<DeviceAppInfo> InstalledApps { get; init; }

    // what GetPurchaseOptions answers: only the App Review screenshot's patch carries it
    public AppPurchaseOptions? PurchaseOptions { get; init; }

    // what the proxy list answers: none on a fresh install, and only a picture of the list (the
    // website's Smart Proxies screenshot) carries some, in its patch
    public IReadOnlyList<AppProxyEndPointInfo> ProxyEndPoints { get; init; } = [];

    // what the split lists of IPs and domains hold: empty, as on a fresh install, unless a patch
    // gives a filled list (the website's pictures of those pages)
    public required SplitDomains SplitDomains { get; init; }
    public required SplitIpsViaApp SplitIpsViaApp { get; init; }
    public required SplitIpsViaDevice SplitIpsViaDevice { get; init; }
    public required IReadOnlyList<string> Filled { get; init; }
    public string? ContractDrift { get; init; }

    // The patches are laid over the recording in order, as a store set's platform file is.
    public static StoreFixture Load(string path, IReadOnlyList<string> patchPaths, string? culture)
    {
        var root = ReadObject(path);
        foreach (var patchPath in patchPaths)
            FixtureComposer.Merge(root, ReadObject(patchPath));

        var filled = new List<string>();
        FillDefaults(root, filled);
        if (culture != null)
            ApplyCulture(root, culture);

        // strict first: the exception names what the API requires and the fixture lacks
        string? drift = null;
        try {
            root.Deserialize<AppInfo>(Options(strict: true));
        }
        catch (JsonException ex) {
            drift = ex.Message;
        }

        var info = root.Deserialize<AppInfo>(Options(strict: false))
                   ?? throw new InvalidOperationException($"{path} holds no app info.");
        var installedApps = root["installedApps"]?.Deserialize<List<DeviceAppInfo>>(Options(strict: false)) ?? [];
        var purchaseOptions = root["purchaseOptions"]?.Deserialize<AppPurchaseOptions>(Options(strict: true));
        var proxyEndPoints = root["proxyEndPoints"]?.Deserialize<List<AppProxyEndPointInfo>>(Options(strict: true)) ?? [];

        return new StoreFixture {
            Info = info, InstalledApps = installedApps, PurchaseOptions = purchaseOptions, ProxyEndPoints = proxyEndPoints,
            SplitDomains = root["splitDomains"]?.Deserialize<SplitDomains>(Options(strict: true))
                           ?? new SplitDomains { Includes = "", Excludes = "", Blocks = "" },
            SplitIpsViaApp = root["splitIpsViaApp"]?.Deserialize<SplitIpsViaApp>(Options(strict: true))
                             ?? new SplitIpsViaApp { Includes = "", Excludes = "", Blocks = "" },
            SplitIpsViaDevice = root["splitIpsViaDevice"]?.Deserialize<SplitIpsViaDevice>(Options(strict: true))
                                ?? new SplitIpsViaDevice { Includes = "", Excludes = "" },
            Filled = filled, ContractDrift = drift
        };
    }

    private static JsonObject ReadObject(string path)
    {
        return JsonNode.Parse(File.ReadAllText(path)) as JsonObject
               ?? throw new InvalidOperationException($"{path} is not a JSON object.");
    }

    // The language, the way the app itself reports one: the person's choice in the settings, and the
    // state's current and system cultures - what the view model reads to pick the words, and what the
    // settings page shows; the Avalonia UI follows the settings first.
    private static void ApplyCulture(JsonObject root, string culture)
    {
        var cultureInfo = CultureInfo.GetCultureInfo(culture);
        JsonObject Culture() => new() { ["code"] = cultureInfo.Name, ["nativeName"] = cultureInfo.NativeName };

        Section(root, "userSettings")["cultureCode"] = cultureInfo.Name;
        var state = Section(root, "state");
        state["currentUiCultureInfo"] = Culture();
        state["systemUiCultureInfo"] = Culture();
    }

    // What the product IS - the theme it wears, its logo, the consent text it shows, the documents
    // it links to - is never invented here. A fixture without them would render the other product's
    // brand, and that screenshot looks right while showing the wrong app. Every product sets these in
    // its options builder (src/apps/<product>/<product>/<Product>AppOptions.cs), the two documents from
    // its private appsettings (Links); AvaloniaUI.Dev's Program.cs lists one product's values side by
    // side, which is the easiest place to copy them from.
    private static readonly string[] ProductIdentity =
        ["uiTheme", "logoAssetPath", "privacyConsentAssetName", "links.privacyPolicy", "links.termsOfUse"];

    private static void FillDefaults(JsonObject root, List<string> filled)
    {
        var descriptor = Section(root, "descriptor");

        var missing = ProductIdentity.Where(path => ValueAt(descriptor, path) is null).ToArray();
        if (missing.Length > 0)
            throw new InvalidOperationException(
                $"The fixture does not say which product it is: descriptor has no {string.Join(", ", missing)}. " +
                "Add them from the product's options builder (src/apps/<product>/<product>/<Product>AppOptions.cs, or " +
                "tools/AvaloniaUI.Dev/Program.cs for a whole product at once). They are never " +
                "filled in here: a screenshot wearing the other product's theme or logo looks right and is wrong.");

        Fill(descriptor, "companyName", "VpnHood", filled, "descriptor");
        // a premium tier that gates nothing: the fixture's own premiumFeatures: [] in the old shape
        Fill(descriptor, "premium", new JsonObject(), filled, "descriptor");
        Fill(descriptor, "authProviderIds", new JsonArray(), filled, "descriptor");
        Fill(descriptor, "isLicenseAgreementRequired", false, filled, "descriptor");
        Fill(descriptor, "isRemoteAccessSupported", false, filled, "descriptor");
        // both products ship the IP-location data, so their store pages show the country split
        Fill(descriptor, "isSplitCountrySupported", true, filled, "descriptor");

        var intents = Section(root, "intentFeatures");
        Fill(intents, "isWebBrowserSupported", true, filled, "intentFeatures");

        // Android 17's Nearby devices: a store page shows the local network as reachable, with nothing to ask
        Fill(intents, "isRequestLocalNetworkSupported", false, filled, "intentFeatures");
        if (root["state"] is JsonObject state)
            Fill(state, "isLocalNetworkAllowed", true, filled, "state");

        if (root["vpnProfileInfos"] is JsonArray profiles)
            for (var i = 0; i < profiles.Count; i++) {
                if (profiles[i] is not JsonObject profile)
                    continue;
                var where = $"vpnProfileInfos[{i}]";
                Fill(profile, "accessCodeRefusal", null, filled, where);
                Fill(profile, "canImportAccessCode", false, filled, where);
                Fill(profile, "canViewAccessCode", false, filled, where);
            }
    }

    private static void Fill(JsonObject obj, string name, JsonNode? value, List<string> filled, string where)
    {
        if (obj.ContainsKey(name))
            return;
        obj[name] = value;
        filled.Add($"{where}.{name}");
    }

    // A dotted path's value ("links.privacyPolicy"), or null where any step of it is missing or null.
    private static JsonNode? ValueAt(JsonObject obj, string path)
    {
        JsonNode? node = obj;
        foreach (var name in path.Split('.'))
            node = (node as JsonObject)?[name];
        return node;
    }

    private static JsonObject Section(JsonObject root, string name)
    {
        return root[name] as JsonObject ?? throw new InvalidOperationException($"The fixture has no '{name}' object.");
    }

    // camelCase and string enums, as the app's web server writes them. Lenient drops the `required`
    // on every member so a fixture behind the contract still loads (with the defaults above and CLR
    // defaults for the rest); strict keeps it, to name the drift.
    private static JsonSerializerOptions Options(bool strict)
    {
        var options = new JsonSerializerOptions {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() }
        };
        if (!strict)
            options.TypeInfoResolver = new DefaultJsonTypeInfoResolver {
                Modifiers = {
                    typeInfo => {
                        foreach (var property in typeInfo.Properties)
                            property.IsRequired = false;
                    }
                }
            };
        return options;
    }
}
