using System.CommandLine;
using VpnHood.Core.Common.Messaging;
using VpnHood.Core.Common.Tokens;
using VpnHood.Core.Server.Access.Managers.FileAccessManagers;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Utils;

namespace VpnHood.App.Server;

// The manager is asked for when a command runs, not when the command line is parsed: its making logs.
public class FileAccessManagerCommand(Func<CancellationToken, Task<FileAccessManager>> getFileAccessManager)
{
    public void AddCommands(Command rootCommand)
    {
        rootCommand.Add(CreatePrintCommand());
        rootCommand.Add(CreateGenerateCommand());
    }

    private Command CreatePrintCommand()
    {
        var command = new Command("print", "Print a token");
        var tokenIdArg = new Argument<string>("tokenId") { Description = "tokenId to print" };
        command.Add(tokenIdArg);

        command.SetAction(async (parseResult, cancellationToken) => {
            var tokenId = parseResult.GetValue(tokenIdArg);
            ArgumentNullException.ThrowIfNull(tokenId);

            await PrintToken(tokenId, cancellationToken).Vhc();
        });
        return command;
    }

    private async Task PrintToken(string tokenId, CancellationToken cancellationToken)
    {
        var fileAccessManager = await getFileAccessManager(cancellationToken).Vhc();
        var accessTokenData = await fileAccessManager.AccessTokenService.Get(tokenId, cancellationToken).Vhc();
        var token = fileAccessManager.GetToken(accessTokenData.AccessToken);
        if (accessTokenData == null) throw new KeyNotFoundException($"Token does not exist! tokenId: {tokenId}");
        var hostName = token.ServerToken.HostName +
                       (token.ServerToken.IsValidHostName ? "" : " (Fake)");
        var endPoints = token.ServerToken.HostEndPoints?.Select(x => x.ToString()) ?? [];

        Console.WriteLine();
        Console.WriteLine("--- Access Usage ---");
        Console.WriteLine();
        Console.WriteLine($"{nameof(accessTokenData.Usage.Sent)}: {VhUtils.FormatBytes(accessTokenData.Usage.Sent)}");
        Console.WriteLine(
            $"{nameof(accessTokenData.Usage.Received)}: {VhUtils.FormatBytes(accessTokenData.Usage.Received)}");

        Console.WriteLine();
        Console.WriteLine("--- Access Token ---");
        Console.WriteLine();
        Console.WriteLine($"{nameof(ServerToken.HostEndPoints)}: {string.Join(",", endPoints)}");
        Console.WriteLine($"{nameof(ServerToken.HostName)}: {hostName}");
        Console.WriteLine($"{nameof(ServerToken.HostPort)}: {token.ServerToken.HostPort}");
        Console.WriteLine("TokenUpdateUrls: " + (VhUtils.IsNullOrEmpty(token.ServerToken.Urls) ? "NotSet" : ""));
        foreach (var url in token.ServerToken.Urls ?? [])
            Console.WriteLine($"\t Url: {url}");

        Console.WriteLine();
        Console.WriteLine("--- AccessKey ---");
        Console.WriteLine();
        Console.WriteLine(token.ToAccessKey());
        Console.WriteLine();
    }

    private Command CreateGenerateCommand()
    {
        var command = new Command("gen", "Generate a token");
        var nameOption = new Option<string?>("-name") {
            Description = "TokenName. Default: <NoName>" 
        };
        var maxClientOption = new Option<int?>("-maxClient") {
            Description = "MaximumClient. Default: 2" 
        };
        var maxTrafficOptions = new Option<int?>("-maxTraffic") {
            Description = "MaximumTraffic in MB. Default: unlimited"
        };
        var maxSpeedOption = new Option<int?>("-maxSpeed") {
            Description = "MaximumSpeed in Mbps for both upload and download. Default: unlimited"
        };
        var expirationTimeOption = new Option<DateTime?>("-expire") {
            Description = "ExpirationTime. Default: Never Expire. Format: 2030/01/25"
        };

        command.Add(nameOption);
        command.Add(maxClientOption);
        command.Add(maxTrafficOptions);
        command.Add(maxSpeedOption);
        command.Add(expirationTimeOption);

        command.SetAction(async (parseResult, cancellationToken) => {
            var fileAccessManager = await getFileAccessManager(cancellationToken).Vhc();
            var maxSpeedMbps = parseResult.GetValue(maxSpeedOption);
            var accessToken = await fileAccessManager.AccessTokenService.Create(cancellationToken,
                tokenName: parseResult.GetValue(nameOption),
                maxClientCount: parseResult.GetValue(maxClientOption) ?? 2,
                maxTrafficByteCount: (parseResult.GetValue(maxTrafficOptions) ?? 0) * 1_000_000L, // over 2 GB too
                expirationTime: parseResult.GetValue(expirationTimeOption),
                maxSpeedMbps: maxSpeedMbps != null ? new Traffic(sent: maxSpeedMbps.Value, received: maxSpeedMbps.Value) : null
            ).Vhc();

            Console.WriteLine("The following token has been generated: ");
            await PrintToken(accessToken.TokenId, cancellationToken).Vhc();
            Console.WriteLine($"Store Token Count: {await fileAccessManager.AccessTokenService.GetTotalCount().Vhc()}");
        });

        return command;
    }
}
