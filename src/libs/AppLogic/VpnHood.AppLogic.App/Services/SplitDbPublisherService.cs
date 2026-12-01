using VpnHood.Core.Filtering.Sqlite;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.AppLogic.App.Services;

/// <summary>
/// Provides the splits' databases to the VPN service: at a connect and at every reconfigure, it asks each split's
/// service for its database and writes the lists the VPN service reads, in its config folder.
/// </summary>
internal class SplitDbPublisherService
{
    private readonly AsyncLock _publishLock = new();
    private readonly string _vpnServiceConfigFolder;
    private readonly SplitCountryService _splitCountryService;
    private readonly SplitIpViaAppService _splitIpViaAppService;
    private readonly SplitDomainService _splitDomainService;
    internal event EventHandler? StateChanged;

    /// <param name="vpnServiceConfigFolder">The VPN service's config folder, the one it is sure to read.</param>
    /// <param name="splitCountryService">The split by country's service.</param>
    /// <param name="splitIpViaAppService">The split by IP address's service.</param>
    /// <param name="splitDomainService">The split by domain's service.</param>
    internal SplitDbPublisherService(
        string vpnServiceConfigFolder,
        SplitCountryService splitCountryService,
        SplitIpViaAppService splitIpViaAppService,
        SplitDomainService splitDomainService)
    {
        _vpnServiceConfigFolder = vpnServiceConfigFolder;
        _splitCountryService = splitCountryService;
        _splitIpViaAppService = splitIpViaAppService;
        _splitDomainService = splitDomainService;
        splitCountryService.StateChanged += SplitService_StateChanged;
        splitIpViaAppService.StateChanged += SplitService_StateChanged;
        splitDomainService.StateChanged += SplitService_StateChanged;
    }

    // A split's database is being built, or checked against its source; only a split in use has one to build
    internal bool IsBusy =>
        _splitCountryService.IsBusy || _splitIpViaAppService.IsBusy || _splitDomainService.IsBusy;

    // One at a time: a connect's and a reconfigure's would build a changed db together, over one temp
    // file, and each manifest write sweeps what the other just listed.
    internal async Task Publish(CancellationToken cancellationToken)
    {
        using var scopeLock = await _publishLock.LockAsync(cancellationToken).Vhc();
        var ipDbFolder = Path.Combine(_vpnServiceConfigFolder, SplitDbManifest.IpFiltersFolderName);
        string?[] ipDbPaths = [
            await _splitCountryService.EnsureSplitIpDb(ipDbFolder, cancellationToken).Vhc(),
            await _splitIpViaAppService.EnsureSplitIpDb(ipDbFolder, cancellationToken).Vhc()
        ];
        await SplitDbManifest.Write(ipDbFolder, ipDbPaths.OfType<string>().ToArray(), cancellationToken).Vhc();

        var domainDbFolder = Path.Combine(_vpnServiceConfigFolder, SplitDbManifest.DomainFiltersFolderName);
        var domainDbPath = await _splitDomainService.EnsureSplitDomainDb(domainDbFolder, cancellationToken).Vhc();
        await SplitDbManifest.Write(domainDbFolder, domainDbPath != null ? [domainDbPath] : [], cancellationToken)
            .Vhc();
    }

    private void SplitService_StateChanged(object? sender, EventArgs e)
    {
        StateChanged?.Invoke(this, EventArgs.Empty);
    }
}
