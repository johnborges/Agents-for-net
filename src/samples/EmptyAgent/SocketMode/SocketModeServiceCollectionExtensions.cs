// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License.

using System;
using System.Net.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace EmptyAgent.SocketMode;

internal static class SocketModeServiceCollectionExtensions
{
    public static IHostApplicationBuilder AddTeamsSocketMode(this IHostApplicationBuilder builder)
    {
        ArgumentNullException.ThrowIfNull(builder);

        builder.Services.Configure<SocketModeOptions>(builder.Configuration.GetSection(SocketModeOptions.SectionName));
        var enabled = builder.Configuration.GetValue("SocketMode:Enabled", false);
        if (!enabled)
        {
            return builder;
        }

        builder.Services.AddHttpClient("TeamsSocketMode");
        builder.Services.TryAddSingleton<ISocketModeClock, SystemSocketModeClock>();
        builder.Services.TryAddSingleton<ISocketModeRandom, SystemSocketModeRandom>();
        builder.Services.TryAddSingleton(sp =>
        {
            var options = sp.GetRequiredService<IOptions<SocketModeOptions>>().Value;
            return SocketModeCredentials.Resolve(sp.GetRequiredService<IConfiguration>(), options);
        });
        builder.Services.TryAddSingleton<ISocketModeTokenProvider>(sp =>
        {
            var httpClient = sp.GetRequiredService<IHttpClientFactory>().CreateClient("TeamsSocketMode");
            return new SocketModeTokenProvider(
                httpClient,
                sp.GetRequiredService<SocketModeCredentials>(),
                sp.GetRequiredService<IOptions<SocketModeOptions>>().Value,
                sp.GetRequiredService<ISocketModeClock>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SocketModeTokenProvider>>());
        });
        builder.Services.TryAddSingleton<ISocketModeConnectClient>(sp =>
        {
            var httpClient = sp.GetRequiredService<IHttpClientFactory>().CreateClient("TeamsSocketMode");
            return new SocketModeConnectClient(
                httpClient,
                sp.GetRequiredService<ISocketModeTokenProvider>(),
                sp.GetRequiredService<IOptions<SocketModeOptions>>().Value,
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SocketModeConnectClient>>());
        });
        builder.Services.TryAddSingleton<ISocketModeHubConnectionFactory, SignalRSocketModeHubConnectionFactory>();
        builder.Services.TryAddSingleton<ISocketModeActivityDispatcher>(sp =>
            new SocketModeActivityDispatcher(
                sp.GetRequiredService<IServiceScopeFactory>(),
                sp.GetRequiredService<SocketModeCredentials>(),
                sp.GetRequiredService<IOptions<SocketModeOptions>>().Value,
                sp.GetRequiredService<ISocketModeClock>(),
                sp.GetRequiredService<Microsoft.Extensions.Logging.ILogger<SocketModeActivityDispatcher>>()));
        builder.Services.AddHostedService<SocketModeHostedService>();
        return builder;
    }
}
