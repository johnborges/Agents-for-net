// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License.

using System;
using System.Net;
using System.Threading;
using System.Threading.Tasks;
using EmptyAgent.SocketMode;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Microsoft.Agents.Samples.EmptyAgent.Tests;

public class SocketModeRegionWorkerTests
{
    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task ConnectFatalStatus_StopsRetrying(HttpStatusCode status)
    {
        var connect = new FakeConnectClient();
        connect.EnqueueFailure(status);
        var clock = new ManualSocketModeClock();
        var worker = CreateWorker(connect, new FakeHubFactory(), clock);

        var run = worker.RunAsync(CancellationToken.None);
        await run.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.Single(connect.Calls);
        Assert.Empty(clock.RequestedDelays);
    }

    [Fact]
    public async Task ConnectTooManyRequests_RespectsRetryAfter()
    {
        var connect = new FakeConnectClient();
        connect.EnqueueFailure(HttpStatusCode.TooManyRequests, TimeSpan.FromSeconds(9));
        connect.EnqueueSuccess();
        var clock = new ManualSocketModeClock();
        var hubs = new FakeHubFactory();
        var worker = CreateWorker(connect, hubs, clock);

        using var cts = new CancellationTokenSource();
        var run = worker.RunAsync(cts.Token);

        var delay = await clock.WaitForDelayAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TimeSpan.FromSeconds(9), delay);
        clock.CompleteNextDelay();

        await WaitUntilAsync(() => hubs.Created.Count == 1);
        cts.Cancel();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, connect.Calls.Count);
    }

    [Fact]
    public async Task ConnectServiceUnavailable_RetriesWithBackoff()
    {
        var connect = new FakeConnectClient();
        connect.EnqueueFailure(HttpStatusCode.ServiceUnavailable);
        connect.EnqueueSuccess();
        var clock = new ManualSocketModeClock();
        var hubs = new FakeHubFactory();
        var worker = CreateWorker(connect, hubs, clock);

        using var cts = new CancellationTokenSource();
        var run = worker.RunAsync(cts.Token);

        var delay = await clock.WaitForDelayAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TimeSpan.FromSeconds(1), delay);
        clock.CompleteNextDelay();

        await WaitUntilAsync(() => hubs.Created.Count == 1);
        cts.Cancel();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(2, connect.Calls.Count);
    }

    [Fact]
    public async Task SocketReadyTimeout_Reconnects()
    {
        var connect = new FakeConnectClient();
        connect.EnqueueSuccess();
        connect.EnqueueSuccess();
        var clock = new ManualSocketModeClock();
        var hubs = new FakeHubFactory { AutoReady = false };
        var options = new SocketModeOptions { SocketReadyTimeout = TimeSpan.FromSeconds(30) };
        var worker = CreateWorker(connect, hubs, clock, options);

        using var cts = new CancellationTokenSource();
        var run = worker.RunAsync(cts.Token);

        await WaitUntilAsync(() => hubs.Created.Count == 1);
        var timeoutDelay = await clock.WaitForDelayAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TimeSpan.FromSeconds(30), timeoutDelay);
        clock.CompleteNextDelay();

        var backoff = await clock.WaitForDelayAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(TimeSpan.FromSeconds(1), backoff);
        hubs.AutoReady = true;
        clock.CompleteNextDelay();

        await WaitUntilAsync(() => hubs.Created.Count == 2 && hubs.Created[1].Started);
        cts.Cancel();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task Rotation_SendsReplaceHeaderAndDrainsPreviousSocket()
    {
        var connect = new FakeConnectClient();
        connect.EnqueueSuccess();
        connect.EnqueueSuccess();
        var clock = new ManualSocketModeClock();
        var hubs = new FakeHubFactory();
        var options = new SocketModeOptions
        {
            RotateBeforeExpiry = TimeSpan.FromSeconds(60),
            DrainDelay = TimeSpan.FromSeconds(5)
        };
        var worker = CreateWorker(connect, hubs, clock, options);

        using var cts = new CancellationTokenSource();
        var run = worker.RunAsync(cts.Token);

        await WaitUntilAsync(() => hubs.Created.Count == 1);
        await clock.CompleteDelayAsync(TimeSpan.FromSeconds(3540), TimeSpan.FromSeconds(5));

        await WaitUntilAsync(() => connect.Calls.Count == 2);
        Assert.Equal("conn-1", connect.Calls[1].ReplacesConnectionId);
        await WaitUntilAsync(() => hubs.Created.Count == 2);

        Assert.False(hubs.Created[0].Stopped);
        await clock.CompleteDelayAsync(TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));

        await WaitUntilAsync(() => hubs.Created[0].Stopped);
        Assert.False(hubs.Created[1].Stopped);

        cts.Cancel();
        await run.WaitAsync(TimeSpan.FromSeconds(5));
    }

    private static SocketModeRegionWorker CreateWorker(
        FakeConnectClient connect,
        FakeHubFactory hubs,
        ManualSocketModeClock clock,
        SocketModeOptions? options = null)
    {
        return new SocketModeRegionWorker(
            "amer",
            connect,
            hubs,
            new RecordingDispatcher(),
            options ?? new SocketModeOptions(),
            clock,
            new FixedSocketModeRandom(),
            NullLogger.Instance);
    }

    private static async Task WaitUntilAsync(Func<bool> condition)
    {
        var start = DateTime.UtcNow;
        while (!condition())
        {
            if (DateTime.UtcNow - start > TimeSpan.FromSeconds(5))
            {
                throw new TimeoutException("Condition was not met.");
            }

            await Task.Yield();
        }
    }
}
