// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License.

using System;
using System.Threading;
using System.Threading.Tasks;

namespace EmptyAgent.SocketMode;

internal interface ISocketModeClock
{
    DateTimeOffset UtcNow { get; }

    Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken);
}

internal sealed class SystemSocketModeClock : ISocketModeClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;

    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        return delay <= TimeSpan.Zero
            ? Task.CompletedTask
            : Task.Delay(delay, cancellationToken);
    }
}

internal interface ISocketModeRandom
{
    double NextDouble();
}

internal sealed class SystemSocketModeRandom : ISocketModeRandom
{
    private readonly Random _random = new();

    public double NextDouble() => _random.NextDouble();
}
