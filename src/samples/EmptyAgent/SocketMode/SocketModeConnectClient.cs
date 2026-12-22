// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License.

using System;
using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace EmptyAgent.SocketMode;

internal interface ISocketModeConnectClient
{
    Task<SocketConnectResponse> ConnectAsync(string region, string? replacesConnectionId, CancellationToken cancellationToken);
}

internal sealed class SocketModeConnectClient : ISocketModeConnectClient
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly ISocketModeTokenProvider _tokenProvider;
    private readonly SocketModeOptions _options;
    private readonly ILogger<SocketModeConnectClient> _logger;

    public SocketModeConnectClient(
        HttpClient httpClient,
        ISocketModeTokenProvider tokenProvider,
        SocketModeOptions options,
        ILogger<SocketModeConnectClient> logger)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _tokenProvider = tokenProvider ?? throw new ArgumentNullException(nameof(tokenProvider));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<SocketConnectResponse> ConnectAsync(string region, string? replacesConnectionId, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(region);

        var token = await _tokenProvider.GetTokenAsync(cancellationToken).ConfigureAwait(false);
        var url = string.Format(CultureInfo.InvariantCulture, _options.ConnectUrlFormat, region);

        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        request.Content = new ByteArrayContent([]);
        request.Content.Headers.ContentLength = 0;
        if (!string.IsNullOrWhiteSpace(replacesConnectionId))
        {
            request.Headers.TryAddWithoutValidation("x-ms-socket-replaces-connection-id", replacesConnectionId);
        }

        HttpResponseMessage response;
        try
        {
            response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            throw new SocketModeConnectException(HttpStatusCode.ServiceUnavailable, $"Connect request for region '{region}' failed: {ex.Message}", innerException: ex);
        }

        using (response)
        {
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (response.IsSuccessStatusCode)
            {
                var session = JsonSerializer.Deserialize<SocketConnectResponse>(body, JsonOptions);
                if (session == null || string.IsNullOrWhiteSpace(session.Url) || string.IsNullOrWhiteSpace(session.AccessToken))
                {
                    throw new SocketModeConnectException(HttpStatusCode.ServiceUnavailable, $"Connect response for region '{region}' was missing url or accessToken.");
                }

                return session;
            }

            var retryAfter = ParseRetryAfter(response);
            var message = $"Connect for region '{region}' failed with HTTP {(int)response.StatusCode}: {body}";
            _logger.LogWarning("{Message}", message);
            throw new SocketModeConnectException(response.StatusCode, message, retryAfter);
        }
    }

    internal static TimeSpan? ParseRetryAfter(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter == null)
        {
            return null;
        }

        if (response.Headers.RetryAfter.Delta is TimeSpan delta)
        {
            return delta;
        }

        if (response.Headers.RetryAfter.Date is DateTimeOffset date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        return null;
    }
}
