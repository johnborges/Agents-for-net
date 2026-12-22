// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License.

using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using EmptyAgent.SocketMode;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Microsoft.Agents.Samples.EmptyAgent.Tests;

public class SocketModeConnectClientTests
{
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task Connect_FatalStatus_ThrowsFatalConnectException(HttpStatusCode status)
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(status)
        {
            Content = new StringContent("denied")
        });
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<SocketModeConnectException>(() => client.ConnectAsync("amer", null, CancellationToken.None));

        Assert.Equal(status, ex.StatusCode);
        Assert.True(ex.IsFatal);
        Assert.Single(handler.Requests);
        Assert.Equal(0, handler.Requests[0].Content?.Headers.ContentLength);
        Assert.Equal("Bearer", handler.Requests[0].Headers.Authorization?.Scheme);
    }

    [Fact]
    public async Task Connect_TooManyRequests_CapturesRetryAfter()
    {
        var handler = new StubHttpMessageHandler(_ =>
        {
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests)
            {
                Content = new StringContent("slow down")
            };
            response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(7));
            return response;
        });
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<SocketModeConnectException>(() => client.ConnectAsync("emea", null, CancellationToken.None));

        Assert.Equal(HttpStatusCode.TooManyRequests, ex.StatusCode);
        Assert.Equal(TimeSpan.FromSeconds(7), ex.RetryAfter);
        Assert.False(ex.IsFatal);
    }

    [Fact]
    public async Task Connect_ServiceUnavailable_IsRetryable()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)
        {
            Content = new StringContent("unavailable")
        });
        var client = CreateClient(handler);

        var ex = await Assert.ThrowsAsync<SocketModeConnectException>(() => client.ConnectAsync("apac", null, CancellationToken.None));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, ex.StatusCode);
        Assert.False(ex.IsFatal);
    }

    [Fact]
    public async Task Connect_SendsReplaceHeaderWhenRotating()
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""{"url":"https://example.test/hub","accessToken":"abc","expiresIn":3600,"protocolVersion":1}""")
        });
        var client = CreateClient(handler);

        var session = await client.ConnectAsync("amer", "old-connection", CancellationToken.None);

        Assert.Equal("https://example.test/hub", session.Url);
        Assert.True(handler.Requests[0].Headers.TryGetValues("x-ms-socket-replaces-connection-id", out var values));
        Assert.Equal("old-connection", Assert.Single(values));
        Assert.Equal(0, handler.Requests[0].Content?.Headers.ContentLength);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task TokenProvider_ClientAuthErrors_AreFatal(HttpStatusCode status)
    {
        var handler = new StubHttpMessageHandler(_ => new HttpResponseMessage(status)
        {
            Content = new StringContent("denied")
        });
        var provider = CreateTokenProvider(handler);

        await Assert.ThrowsAsync<SocketModeFatalException>(() => provider.GetTokenAsync(CancellationToken.None));
    }

    [Theory]
    [InlineData(HttpStatusCode.TooManyRequests)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.InternalServerError)]
    public async Task TokenProvider_TransientErrors_AreRetryable(HttpStatusCode status)
    {
        var handler = new StubHttpMessageHandler(_ =>
        {
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent("retry")
            };
            if (status == HttpStatusCode.TooManyRequests)
            {
                response.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromSeconds(4));
            }

            return response;
        });
        var provider = CreateTokenProvider(handler);

        var ex = await Assert.ThrowsAsync<SocketModeConnectException>(() => provider.GetTokenAsync(CancellationToken.None));
        Assert.Equal(status, ex.StatusCode);
        Assert.False(ex.IsFatal);
        if (status == HttpStatusCode.TooManyRequests)
        {
            Assert.Equal(TimeSpan.FromSeconds(4), ex.RetryAfter);
        }
    }

    [Fact]
    public async Task TokenProvider_CachesAndRefreshesBeforeExpiry()
    {
        var calls = 0;
        var handler = new StubHttpMessageHandler(_ =>
        {
            calls++;
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("""{"access_token":"token-1","expires_in":3600}""")
            };
        });
        var clock = new ManualSocketModeClock();
        var provider = CreateTokenProvider(handler, clock);

        var first = await provider.GetTokenAsync(CancellationToken.None);
        var second = await provider.GetTokenAsync(CancellationToken.None);

        Assert.Equal("token-1", first);
        Assert.Equal(first, second);
        Assert.Equal(1, calls);

        clock.UtcNow = clock.UtcNow.AddMinutes(56);
        await provider.GetTokenAsync(CancellationToken.None);
        Assert.Equal(2, calls);
    }

    private static SocketModeTokenProvider CreateTokenProvider(HttpMessageHandler handler, ManualSocketModeClock? clock = null)
    {
        return new SocketModeTokenProvider(
            new HttpClient(handler),
            new SocketModeCredentials { ClientId = "client", ClientSecret = "secret", TenantId = "tenant" },
            new SocketModeOptions(),
            clock ?? new ManualSocketModeClock(),
            NullLogger<SocketModeTokenProvider>.Instance);
    }

    private static SocketModeConnectClient CreateClient(HttpMessageHandler handler)
    {
        return new SocketModeConnectClient(
            new HttpClient(handler),
            new StaticTokenProvider(),
            new SocketModeOptions(),
            NullLogger<SocketModeConnectClient>.Instance);
    }

    private sealed class StaticTokenProvider : ISocketModeTokenProvider
    {
        public Task<string> GetTokenAsync(CancellationToken cancellationToken) => Task.FromResult("test-token");
    }
}
