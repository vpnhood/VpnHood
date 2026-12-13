using Microsoft.Extensions.Logging;
using VpnHood.Core.Client.VpnServices.Abstractions;
using VpnHood.Core.Client.VpnServices.Abstractions.Messaging;
using VpnHood.Core.Client.VpnServices.Abstractions.Requests;
using VpnHood.Net.Toolkit.ApiClients;
using VpnHood.Net.Toolkit.Extensions;
using VpnHood.Net.Toolkit.Logging;
using VpnHood.Net.Toolkit.Streams;

namespace VpnHood.Core.Client.VpnServices.Host;

internal class ApiController : IDisposable
{
    private bool _disposed;
    private readonly VpnServiceHost _vpnHoodService;
    private readonly IMessageListener _messageListener;
    private readonly CancellationTokenSource _cancellationTokenSource = new();
    private VpnHoodClient VpnHoodClient => _vpnHoodService.RequiredClient;

    public ApiController(VpnServiceHost vpnHoodService, IMessageListener messageListener)
    {
        _vpnHoodService = vpnHoodService;
        _messageListener = messageListener;

        // start listening for messages; the transport owns connection/endpoint/key concerns
        _ = _messageListener.Start(ProcessMessageAsync, _cancellationTokenSource.Token);
        VhLogger.Instance.LogDebug("VpnService ApiController has been started.");
    }

    // Handle a single request message and return the response payload. The transport is
    // responsible for framing, connections, endpoints and authentication.
    public async Task<Memory<byte>> ProcessMessageAsync(Memory<byte> request, CancellationToken cancellationToken)
    {
        try {
            // the request payload carries [len][requestType][len][requestBody] (StreamUtils framing)
            using var requestStream = new MemoryStream(request.Length);
            await requestStream.WriteAsync(request, cancellationToken).Vhc();
            requestStream.Position = 0;

            var result = await ProcessRequestInternal(requestStream, cancellationToken).Vhc();
            return BuildResponseBuffer(await UpdateConnectionInfo(cancellationToken).Vhc(), result, apiError: null);
        }
        catch (Exception ex) {
            VhLogger.Instance.LogDebug(ex, "Could not handle API request.");
            return BuildResponseBuffer(await UpdateConnectionInfo(cancellationToken).Vhc(),
                result: null, apiError: ex.ToApiError());
        }
    }

    private static Memory<byte> BuildResponseBuffer(ConnectionInfo connectionInfo, object? result, ApiError? apiError)
    {
        var response = new ApiResponse<object> {
            ConnectionInfo = connectionInfo,
            ApiError = apiError,
            Result = result
        };

        // raw JSON bytes; the transport adds its own framing
        return System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(response);
    }

    private Task<ConnectionInfo> UpdateConnectionInfo(CancellationToken cancellationToken)
    {
        return _vpnHoodService.UpdateConnectionInfoForAnswer(cancellationToken);
    }

    private async Task<object?> ProcessRequestInternal(Stream stream, CancellationToken cancellationToken)
    {
        // read request type
        var requestType = await StreamUtils.ReadObjectAsync<string>(stream, cancellationToken).Vhc();
        VhLogger.Instance.LogTrace("ApiController is reading a request: {RequestType}", requestType);

        switch (requestType) {
            // handle connection info request
            case nameof(ApiGetConnectionInfoRequest):
                await GetConnectionInfo(
                    await StreamUtils.ReadObjectAsync<ApiGetConnectionInfoRequest>(stream, cancellationToken).Vhc(),
                    cancellationToken).Vhc();
                return null;

            case nameof(ApiSetAdOkRequest):
                await SetAdOk(
                    await StreamUtils.ReadObjectAsync<ApiSetAdOkRequest>(stream, cancellationToken).Vhc(),
                    cancellationToken).Vhc();
                return null;

            // handle ad request
            case nameof(ApiAdFailedRequest):
                await SetAdFailed(
                    await StreamUtils.ReadObjectAsync<ApiAdFailedRequest>(stream, cancellationToken).Vhc(),
                    cancellationToken).Vhc();
                return null;

            // handle ad reward request
            case nameof(ApiSetWaitForAdRequest):
                await SetWaitForAd(
                    await StreamUtils.ReadObjectAsync<ApiSetWaitForAdRequest>(stream, cancellationToken).Vhc(),
                    cancellationToken).Vhc();
                return null;

            case nameof(ApiReconfigureRequest):
                await Reconfigure(
                    await StreamUtils.ReadObjectAsync<ApiReconfigureRequest>(stream, maxLength: 0xFFFFFF,
                        cancellationToken).Vhc(),
                    cancellationToken).Vhc();
                return null;

            // handle disconnect request
            case nameof(ApiDisconnectRequest):
                await Disconnect(
                    await StreamUtils.ReadObjectAsync<ApiDisconnectRequest>(stream, cancellationToken).Vhc(),
                    cancellationToken).Vhc();
                return null;

            default:
                throw new InvalidOperationException($"Unknown request type: {requestType}");
        }
    }

    // nothing of its own: every answer carries the state, made once for it, where this made it twice, each time saving
    // the proxies' statuses and writing the status file
    private static Task GetConnectionInfo(ApiGetConnectionInfoRequest request, CancellationToken cancellationToken)
    {
        _ = request;
        _ = cancellationToken;
        return Task.CompletedTask;
    }

    private Task Disconnect(ApiDisconnectRequest request, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        _ = request;

        // don't await; let disconnect run in the background so we can return the response quickly
        _ = _vpnHoodService.TryDisconnect();
        return Task.CompletedTask;
    }

    private Task Reconfigure(ApiReconfigureRequest request, CancellationToken cancellationToken)
    {
        return _vpnHoodService.Reconfigurer.Reconfigure(request.Params, cancellationToken);
    }

    // The session an ad's request names, read once, and the one acted on: a request that waited past its session's end
    // would otherwise reach the session made since, a wait's putting that one's traffic around the tunnel. One that
    // names none, from an older app, takes the session of the moment
    private IClientSession GetAdSession(string? localSessionId)
    {
        var session = VpnHoodClient.RequiredSession;
        if (localSessionId != null && session.Info.LocalSessionId != localSessionId)
            throw new InvalidOperationException("The session the ad was for has ended.");

        return session;
    }

    private Task SetWaitForAd(ApiSetWaitForAdRequest request, CancellationToken cancellationToken)
    {
        _ = cancellationToken;

        // Do not await, we should not hold up the API response, the client will call SetAdOk or SetAdFailed when the ad is done
        // Do not use request cancellation token
        var adHandler = GetAdSession(request.LocalSessionId).AdHandler;
        _ = adHandler.WaitForAd(CancellationToken.None);
        return Task.CompletedTask;
    }

    private async Task SetAdOk(ApiSetAdOkRequest request, CancellationToken cancellationToken)
    {
        var adHandler = GetAdSession(request.LocalSessionId).AdHandler;

        // a rewarded result for a session that names itself needs its wait, as no other asked for it, whether or not it
        // carries the ad's data
        if (request is { IsRewarded: true, LocalSessionId: not null } && !adHandler.IsWaitingForAd)
            throw new InvalidOperationException("The session waits for no ad to reward.");

        // Send rewarded ad result if it exists
        if (request.IsRewarded && !string.IsNullOrEmpty(request.AdResult.AdData)) {
            await adHandler.SendRewardedAdData(request.AdResult.AdData, cancellationToken).Vhc();
            return;
        }

        adHandler.SetAdOk();
    }

    private Task SetAdFailed(ApiAdFailedRequest request, CancellationToken cancellationToken)
    {
        _ = cancellationToken;
        var adHandler = GetAdSession(request.LocalSessionId).AdHandler;
        adHandler.SetAdFailed(request.ApiError?.ToException() ?? new Exception("Failed to load ad."),
            request.TryNextRoute);

        return Task.CompletedTask;
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, true))
            return;

        _cancellationTokenSource.TryCancel();
        _cancellationTokenSource.Dispose();
        _messageListener.Dispose();
    }
}