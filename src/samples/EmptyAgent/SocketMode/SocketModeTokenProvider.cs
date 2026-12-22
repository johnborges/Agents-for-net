// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License.

using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace EmptyAgent.SocketMode;

internal interface ISocketModeTokenProvider
{
    Task<string> GetTokenAsync(CancellationToken cancellationToken);
}

internal sealed class SocketModeTokenProvider : ISocketModeTokenProvider
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly HttpClient _httpClient;
    private readonly SocketModeCredentials _credentials;
    private readonly SocketModeOptions _options;
    private readonly ISocketModeClock _clock;
    private readonly ILogger<SocketModeTokenProvider> _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);

    private string? _cachedToken;
    private DateTimeOffset _refreshAt = DateTimeOffset.MinValue;

    public SocketModeTokenProvider(
        HttpClient httpClient,
        SocketModeCredentials credentials,
        SocketModeOptions options,
        ISocketModeClock clock,
        ILogger<SocketModeTokenProvider> logger)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<string> GetTokenAsync(CancellationToken cancellationToken)
    {
        if (TryGetCachedToken(out var cached))
        {
            return cached;
        }

        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (TryGetCachedToken(out cached))
            {
                return cached;
            }

            var tokenUrl = string.Format(_options.TokenAuthorityFormat, _credentials.TenantId);
            using var request = new HttpRequestMessage(HttpMethod.Post, tokenUrl)
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "client_credentials",
                    ["client_id"] = _credentials.ClientId,
                    ["client_secret"] = _credentials.ClientSecret,
                    ["scope"] = "https://api.botframework.com/.default"
                })
            };

            HttpResponseMessage response;
            try
            {
                response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException || (ex is TaskCanceledException && !cancellationToken.IsCancellationRequested))
            {
                throw new SocketModeConnectException(HttpStatusCode.ServiceUnavailable, $"Token request failed: {ex.Message}", innerException: ex);
            }

            using (response)
            {
                var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    var status = response.StatusCode;
                    if (status is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                    {
                        throw new SocketModeFatalException($"Token request failed with HTTP {(int)status}.");
                    }

                    var retryAfter = SocketModeConnectClient.ParseRetryAfter(response);
                    throw new SocketModeConnectException(status, $"Token request failed with HTTP {(int)status}.", retryAfter);
                }

                var token = JsonSerializer.Deserialize<SocketTokenResponse>(body, JsonOptions);
                if (string.IsNullOrWhiteSpace(token?.AccessToken))
                {
                    throw new SocketModeFatalException("Token response did not include an access_token.");
                }

                var lifetime = TimeSpan.FromSeconds(Math.Max(token.ExpiresIn, 1));
                var skew = _options.TokenRefreshSkew < lifetime ? _options.TokenRefreshSkew : TimeSpan.FromSeconds(Math.Max(lifetime.TotalSeconds / 10, 1));
                _cachedToken = token.AccessToken;
                _refreshAt = _clock.UtcNow + lifetime - skew;
                _logger.LogDebug("Acquired Bot Framework token; refreshing at {RefreshAt:o}.", _refreshAt);
                return _cachedToken;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    private bool TryGetCachedToken(out string token)
    {
        if (!string.IsNullOrEmpty(_cachedToken) && _clock.UtcNow < _refreshAt)
        {
            token = _cachedToken;
            return true;
        }

        token = string.Empty;
        return false;
    }
}
