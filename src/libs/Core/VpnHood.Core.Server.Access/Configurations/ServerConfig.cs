using System.Net;
using System.Text.Json.Serialization;
using VpnHood.Net.Toolkit.Converters;
using VpnHood.Net.Toolkit.Net;

namespace VpnHood.Core.Server.Access.Configurations;

/// <summary>
/// Represents a VPN server's configuration, as its access manager gives it
/// (<see cref="Managers.IAccessManager.Server_Configure"/>) and a local file may override.
/// </summary>
/// <remarks>
/// A setting left <see langword="null"/> takes its default, which the property of its name ending in <c>Value</c>
/// gives. In JSON, the four groups are named <c>Tracking</c>, <c>Session</c>, <c>NetFilter</c> and <c>Os</c>.
/// </remarks>
public class ServerConfig
{
    /// <summary>Gets or sets what the server's track log records.</summary>
    [JsonPropertyName("Tracking")]
    public TrackingOptions TrackingOptions { get; set; } = new();

    /// <summary>Gets or sets the limits, timeouts and buffers of the server's sessions.</summary>
    [JsonPropertyName("Session")]
    public SessionOptions SessionOptions { get; set; } = new();

    /// <summary>Gets or sets which of its clients' traffic the server lets through.</summary>
    [JsonPropertyName("NetFilter")]
    public NetFilterOptions NetFilterOptions { get; set; } = new();

    /// <summary>
    /// Gets or sets what the server sets on its machine's operating system, where it manages it (Linux).
    /// </summary>
    // filled in place, so an old name read before the group keeps its value
    [JsonPropertyName("Os")]
    [JsonObjectCreationHandling(JsonObjectCreationHandling.Populate)]
    public OsOptions OsOptions { get; set; } = new();

    /// <summary>
    /// Gets or sets the TCP endpoints the server listens on, or <see langword="null"/> for port 443 on every IPv4 and
    /// IPv6 address.
    /// </summary>
    [JsonConverter(typeof(ArrayConverter<IPEndPoint, IPEndPointConverter>))]
    public IPEndPoint[]? TcpEndPoints { get; set; }

    /// <summary>
    /// Gets or sets the endpoints of the tunnel's UDP channel, or <see langword="null"/> for none.
    /// </summary>
    [JsonConverter(typeof(ArrayConverter<IPEndPoint, IPEndPointConverter>))]
    public IPEndPoint[]? UdpEndPoints { get; set; }

    /// <summary>
    /// Gets or sets the endpoints the server takes QUIC on, or <see langword="null"/> for none.
    /// </summary>
    [JsonConverter(typeof(ArrayConverter<IPEndPoint, IPEndPointConverter>))]
    public IPEndPoint[]? QuicEndPoints { get; set; }

    /// <summary>
    /// Gets or sets the reverse proxies whose published addresses the server trusts to name the client's IP in
    /// X-Forwarded-For, which the access manager locks and locates; or <see langword="null"/> for Cloudflare's alone.
    /// </summary>
    /// <remarks>Any other sender is taken at its own address.</remarks>
    public ReverseProxyProvider[]? ReverseProxyProviders { get; set; }

    /// <summary>
    /// Gets or sets more addresses the server trusts to name the client's IP in X-Forwarded-For, or
    /// <see langword="null"/> for none.
    /// </summary>
    public IpRange[]? ReverseProxyIpRanges { get; set; }

    /// <summary>
    /// Gets or sets the DNS servers the server gives its clients, which its filter lets out of its ranges, or
    /// <see langword="null"/> for Google's.
    /// </summary>
    [JsonConverter(typeof(ArrayConverter<IPAddress, IPAddressConverter>))]
    public IPAddress[]? DnsServers { get; set; }

    /// <summary>
    /// Gets or sets how often the server sends its status to the access manager, or <see langword="null"/> for 2
    /// minutes; the sessions' sync interval (<see cref="SessionOptions.SyncInterval"/>) caps it.
    /// </summary>
    [JsonConverter(typeof(TimeSpanConverter))]
    public TimeSpan? UpdateStatusInterval { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether the server's logging redacts the addresses and IDs it formats, which the
    /// tracking options' records and some reports leave as they are, or <see langword="null"/> for
    /// <see langword="true"/>.
    /// </summary>
    public bool? LogAnonymizer { get; set; }

    /// <summary>
    /// Gets or sets the server's secret, which the server token carries and the requests' proofs come from, or
    /// <see langword="null"/> to keep the server's own.
    /// </summary>
    public byte[]? ServerSecret { get; set; }

    /// <summary>
    /// Gets or sets the configuration's code, which the server reports in its status: an answer with another code makes
    /// it ask for its configuration again. The default is empty.
    /// </summary>
    public string ConfigCode { get; set; } = string.Empty;

    /// <summary>Gets or sets <see cref="OsOptions.SwapMemorySizeMb"/> by its name outside <see cref="OsOptions"/>.</summary>
    /// <remarks>
    /// Compatibility (2026-11): servers before the <c>Os</c> group read it here, and older settings files hold it
    /// here; drop once no supported server is that old.
    /// </remarks>
    [Obsolete("Use OsOptions.SwapMemorySizeMb.")]
    public int? SwapMemorySizeMb {
        get => OsOptions.SwapMemorySizeMb;
        set => OsOptions.SwapMemorySizeMb = value;
    }

    /// <summary>
    /// Gets or sets <see cref="OsOptions.AddListenerIpsToNetwork"/> by its name outside <see cref="OsOptions"/>.
    /// </summary>
    /// <remarks>
    /// Compatibility (2026-11): servers before the <c>Os</c> group read it here, and older settings files hold it
    /// here; drop once no supported server is that old.
    /// </remarks>
    [Obsolete("Use OsOptions.AddListenerIpsToNetwork.")]
    public string? AddListenerIpsToNetwork {
        get => OsOptions.AddListenerIpsToNetwork;
        set => OsOptions.AddListenerIpsToNetwork = value;
    }

    /// <summary>
    /// Gets or sets the TLS certificates the server presents; at least one is required. The default is none.
    /// </summary>
    public CertificateData[] Certificates { get; set; } = [];

    /// <summary>
    /// Gets or sets <see cref="OsOptions.TcpCongestionControl"/> by its name outside <see cref="OsOptions"/>.
    /// </summary>
    /// <remarks>
    /// Compatibility (2026-11): servers before the <c>Os</c> group read it here, and older settings files hold it
    /// here; drop once no supported server is that old.
    /// </remarks>
    [Obsolete("Use OsOptions.TcpCongestionControl.")]
    public string? TcpCongestionControl {
        get => OsOptions.TcpCongestionControl;
        set => OsOptions.TcpCongestionControl = value;
    }

    /// <summary>
    /// Gets or sets a value indicating whether the server answers ACME HTTP-01 challenges on port 80 of its TCP
    /// endpoints' addresses, with the access manager's key authorizations, or <see langword="null"/> for
    /// <see langword="false"/>.
    /// </summary>
    public bool? EnableHttp01Challenge { get; set; }

    /// <summary>
    /// Gets or sets the key of the server's speed test, or <see langword="null"/> for none, which turns it off.
    /// </summary>
    /// <remarks>
    /// With a key, the server serves a page at <c>/speedtest/{key}/</c> on its TCP endpoints that measures the
    /// connection to the server without the VPN, and plain endpoints beside it for tools such as curl:
    /// <c>ping</c>, <c>download?bytes={count}</c> and <c>upload</c> (POST). A request without the key gets the same
    /// answer as any other. A key takes at least 4 letters, digits, <c>-</c> or <c>_</c>, as many more as its
    /// operator likes; with any other, the server logs a warning and keeps the speed test off. An empty key turns it
    /// off, a local file's over the access manager's too. While it is on, the key that the server's secret gives
    /// (<c>SpeedTestKeys.FromServerSecret</c>) opens it too, so an app can run it with its access key, which carries the
    /// secret. A new key ends the transfers the old one let in; each transfer ends after 5 minutes,
    /// or 30 seconds without a byte, and the server runs 16 at once.
    /// </remarks>
    public string? SpeedTestKey { get; set; }

    /// <summary>Gets <see cref="TcpEndPoints"/>, or its default: port 443 on every IPv4 and IPv6 address.</summary>
    [JsonIgnore]
    public IPEndPoint[] TcpEndPointsValue =>
        TcpEndPoints ?? [new IPEndPoint(IPAddress.Any, 443), new IPEndPoint(IPAddress.IPv6Any, 443)];

    /// <summary>Gets <see cref="QuicEndPoints"/>, or its default, none.</summary>
    [JsonIgnore]
    public IPEndPoint[] QuicEndPointsValue =>
        QuicEndPoints ?? [];

    /// <summary>Gets <see cref="UdpEndPoints"/>, or its default, none.</summary>
    [JsonIgnore]
    public IPEndPoint[] UdpEndPointsValue =>
        UdpEndPoints ?? [];

    /// <summary>
    /// Gets <see cref="ReverseProxyProviders"/>, or its default, Cloudflare alone: not CloudFront, as edge code on any
    /// AWS account may write X-Forwarded-For, and CloudFront marks none of it.
    /// </summary>
    [JsonIgnore]
    public ReverseProxyProvider[] ReverseProxyProvidersValue =>
        ReverseProxyProviders ?? [ReverseProxyProvider.Cloudflare];

    /// <summary>Gets <see cref="ReverseProxyIpRanges"/>, or its default, none.</summary>
    [JsonIgnore]
    public IpRange[] ReverseProxyIpRangesValue => ReverseProxyIpRanges ?? [];

    /// <summary>Gets <see cref="DnsServers"/>, or its default, Google's.</summary>
    [JsonIgnore]
    public IPAddress[] DnsServersValue => DnsServers ?? [.. IPAddressUtil.GoogleDnsServers];

    /// <summary>Gets <see cref="UpdateStatusInterval"/>, or its default, 2 minutes.</summary>
    [JsonIgnore]
    public TimeSpan UpdateStatusIntervalValue => UpdateStatusInterval ?? TimeSpan.FromSeconds(120);

    /// <summary>Gets <see cref="LogAnonymizer"/>, or its default, <see langword="true"/>.</summary>
    [JsonIgnore]
    public bool LogAnonymizerValue => LogAnonymizer ?? true;

    /// <summary>Gets <see cref="EnableHttp01Challenge"/>, or its default, <see langword="false"/>.</summary>
    [JsonIgnore]
    public bool EnableHttp01ChallengeValue => EnableHttp01Challenge ?? false;

    /// <summary>
    /// Copies over this configuration each setting another one sets, but its code and its certificates, as a local
    /// file's over the access manager's.
    /// </summary>
    /// <param name="obj">The configuration whose settings win where it sets them.</param>
    public void Merge(ServerConfig obj)
    {
        TrackingOptions.Merge(obj.TrackingOptions);
        SessionOptions.Merge(obj.SessionOptions);
        NetFilterOptions.Merge(obj.NetFilterOptions);
        OsOptions.Merge(obj.OsOptions);
        if (obj.TcpEndPoints != null) TcpEndPoints = obj.TcpEndPoints;
        if (obj.UdpEndPoints != null) UdpEndPoints = obj.UdpEndPoints;
        if (obj.QuicEndPoints != null) QuicEndPoints = obj.QuicEndPoints;
        if (obj.ReverseProxyProviders != null) ReverseProxyProviders = obj.ReverseProxyProviders;
        if (obj.ReverseProxyIpRanges != null) ReverseProxyIpRanges = obj.ReverseProxyIpRanges;
        if (obj.UpdateStatusInterval != null) UpdateStatusInterval = obj.UpdateStatusInterval;
        if (obj.DnsServers != null) DnsServers = obj.DnsServers;
        if (obj.LogAnonymizer != null) LogAnonymizer = obj.LogAnonymizer;
        if (obj.ServerSecret != null) ServerSecret = obj.ServerSecret;
        if (obj.EnableHttp01Challenge != null) EnableHttp01Challenge = obj.EnableHttp01Challenge;
        if (obj.SpeedTestKey != null) SpeedTestKey = obj.SpeedTestKey;
    }

    /// <summary>
    /// Sets each setting left <see langword="null"/> to its default, so the configuration shows the values it runs with;
    /// the QUIC endpoints, the server's secret and the thread, swap and interface settings stay as they are.
    /// </summary>
    public void ApplyDefaults()
    {
        TrackingOptions.ApplyDefaults();
        SessionOptions.ApplyDefaults();
        NetFilterOptions.ApplyDefaults();
        OsOptions.ApplyDefaults();
        TcpEndPoints = TcpEndPointsValue;
        UdpEndPoints = UdpEndPointsValue;
        ReverseProxyProviders = ReverseProxyProvidersValue;
        ReverseProxyIpRanges = ReverseProxyIpRangesValue;
        DnsServers = DnsServersValue;
        UpdateStatusInterval = UpdateStatusIntervalValue;
        LogAnonymizer = LogAnonymizerValue;
        EnableHttp01Challenge = EnableHttp01ChallengeValue;
    }
}