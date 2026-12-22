// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License.

using System;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace EmptyAgent.SocketMode;

internal sealed class SocketModeHostedService : BackgroundService
{
    private readonly SocketModeOptions _options;
    private readonly ISocketModeConnectClient _connectClient;
    private readonly ISocketModeHubConnectionFactory _hubFactory;
    private readonly ISocketModeActivityDispatcher _dispatcher;
    private readonly ISocketModeClock _clock;
    private readonly ISocketModeRandom _random;
    private readonly ILogger<SocketModeHostedService> _logger;

    public SocketModeHostedService(
        IOptions<SocketModeOptions> options,
        ISocketModeConnectClient connectClient,
        ISocketModeHubConnectionFactory hubFactory,
        ISocketModeActivityDispatcher dispatcher,
        ISocketModeClock clock,
        ISocketModeRandom random,
        ILogger<SocketModeHostedService> logger)
    {
        _options = options?.Value ?? throw new ArgumentNullException(nameof(options));
        _connectClient = connectClient ?? throw new ArgumentNullException(nameof(connectClient));
        _hubFactory = hubFactory ?? throw new ArgumentNullException(nameof(hubFactory));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _random = random ?? throw new ArgumentNullException(nameof(random));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var regions = (_options.Regions ?? [])
            .Where(region => !string.IsNullOrWhiteSpace(region))
            .Select(region => region.Trim().ToLowerInvariant())
            .Distinct()
            .ToArray();

        if (regions.Length == 0)
        {
            regions = ["amer", "emea", "apac"];
        }

        _logger.LogInformation("Starting Teams Socket Mode for regions: {Regions}.", string.Join(", ", regions));

        var workers = regions.Select(region =>
        {
            var worker = new SocketModeRegionWorker(
                region,
                _connectClient,
                _hubFactory,
                _dispatcher,
                _options,
                _clock,
                _random,
                _logger);
            return worker.RunAsync(stoppingToken);
        });

        await Task.WhenAll(workers).ConfigureAwait(false);
    }
}
