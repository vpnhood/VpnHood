using System.Net;
using Microsoft.Extensions.Logging;
using VpnHood.AppLogic.Api.Exceptions;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Net;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.App.Diagnosing;

internal class Diagnoser
{
    public IPAddress[] TestPingIpAddresses { get; set; } = [
        IPAddressUtil.KidsSafeCloudflareDnsServers.First(x => x.IsV4),
        IPAddressUtil.GoogleDnsServers.First(x => x.IsV4)
    ];

    public IPEndPoint[] TestNsIpEndPoints { get; set; } = [
        new(IPAddressUtil.KidsSafeCloudflareDnsServers.First(x => x.IsV4), 53),
        new(IPAddressUtil.GoogleDnsServers.First(x => x.IsV4), 53)
    ];

    public Uri[] TestHttpUris { get; set; } =
        [new("https://weather.com/"), new("https://www.who.int/"), new("https://www.microsoft.com/")];

    public TimeSpan HttpTimeout { get; set; } = TimeSpan.FromSeconds(10);
    public TimeSpan NsTimeout { get; set; } = TimeSpan.FromSeconds(10);

    public event EventHandler? StateChanged;

    public bool IsWorking {
        get;
        private set {
            if (value == field) return;
            field = value;
            Task.Run(() => StateChanged?.Invoke(this, EventArgs.Empty));
        }
    }

    public async Task CheckEndPoints(IPEndPoint[] ipEndPoints, CancellationToken cancellationToken)
    {
        IsWorking = true;
        using var workScope = new AutoDispose(() => IsWorking = false);

        // check if there is any endpoint
        if (ipEndPoints.Length == 0)
            throw new ArgumentException("There are no endpoints.", nameof(ipEndPoints));

        // ping server
        VhLogger.Instance.LogInformation("Checking the endpoints via ping...");
        if (!await IPAddressUtil.IsIpv6Supported(cancellationToken).Vhc() && ipEndPoints.Any(x => x.IsV6)) {
            VhLogger.Instance.LogInformation("IpV6 is not supported. Excluding IpV6 addresses");
            ipEndPoints = ipEndPoints.Where(x => !x.Address.IsV6).ToArray();
        }

        // check ping
        var pingRes = await DiagnoseUtil
            .CheckPing(ipEndPoints.Select(x => x.Address).ToArray(), NsTimeout, cancellationToken)
            .Vhc();

        if (pingRes == null)
            VhLogger.Instance.LogInformation("At least an endpoint has been pinged successfully.");
        else
            VhLogger.Instance.LogWarning(
                $"Could not ping any endpoints. EndPointCount: {ipEndPoints.Length}, Error: {pingRes.Message}");
    }

    public async Task CheckPureNetwork(CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        VhLogger.Instance.LogInformation("Checking the Internet connection...");
        var isOnline = await NetworkCheck(successOnAny: true, checkPing: true, checkUdp: true, cancellationToken).Vhc();

        // A canceled check is no verdict: its probes failed for the cancel, which read as no internet, or one passed
        // before it, which read as a network that works under a connect its caller had canceled.
        cancellationToken.ThrowIfCancellationRequested();
        if (!isOnline)
            throw new NoInternetException();
    }

    public async Task CheckVpnNetwork(CancellationToken cancellationToken)
    {
        VhLogger.Instance.LogInformation("Checking the Vpn Connection...");
        await Task.Delay(2000, cancellationToken).Vhc(); // connections can not be established on android immediately
        var isStable = await NetworkCheck(successOnAny: false, checkPing: true, checkUdp: true, cancellationToken).Vhc();

        // as for the network: a canceled check is no verdict
        cancellationToken.ThrowIfCancellationRequested();
        if (!isStable)
            throw new NoStableVpnException();

        VhLogger.Instance.LogInformation("VPN has been established and tested successfully.");
    }

    private async Task<bool> NetworkCheck(bool successOnAny, bool checkPing, bool checkUdp,
        CancellationToken cancellationToken)
    {
        IsWorking = true;
        using var workScope = new AutoDispose(() => IsWorking = false);

        var taskPing = checkPing
            ? DiagnoseUtil.CheckPing(TestPingIpAddresses, NsTimeout, cancellationToken)
            : Task.FromResult<Exception?>(null);

        var taskUdp = checkUdp
            ? DiagnoseUtil.CheckUdp(TestNsIpEndPoints, NsTimeout, cancellationToken)
            : Task.FromResult<Exception?>(null);

        using var httpClient = new HttpClient();
        var taskHttps = DiagnoseUtil.CheckHttps(TestHttpUris, HttpTimeout, cancellationToken);

        try {
            await Task.WhenAll(taskPing, taskUdp, taskHttps).Vhc();

            // a ping the OS refuses this app (DiagnoseUtil.IsPingRefused) tells nothing either way, so the check
            // goes by the others
            Exception?[] results = DiagnoseUtil.IsPingRefused(taskPing.Result)
                ? [taskUdp.Result, taskHttps.Result]
                : [taskPing.Result, taskUdp.Result, taskHttps.Result];
            return successOnAny ? results.Any(x => x == null) : results.All(x => x == null);
        }
        catch (Exception) {
            cancellationToken
                .ThrowIfCancellationRequested(); // change aggregate exception to operation canceled exception
            throw;
        }
    }
}