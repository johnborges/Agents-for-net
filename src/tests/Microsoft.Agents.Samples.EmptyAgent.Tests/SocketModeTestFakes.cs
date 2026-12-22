// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using EmptyAgent.SocketMode;

namespace Microsoft.Agents.Samples.EmptyAgent.Tests;

internal sealed class ManualSocketModeClock : ISocketModeClock
{
    private readonly ConcurrentQueue<PendingDelay> _pending = new();
    private readonly SemaphoreSlim _delayPosted = new(0);

    public DateTimeOffset UtcNow { get; set; } = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    public IReadOnlyCollection<TimeSpan> RequestedDelays => _requested;
    private readonly List<TimeSpan> _requested = [];

    public Task DelayAsync(TimeSpan delay, CancellationToken cancellationToken)
    {
        var pending = new PendingDelay(delay);
        lock (_requested)
        {
            _requested.Add(delay);
        }

        _pending.Enqueue(pending);
        _delayPosted.Release();
        cancellationToken.Register(() => pending.Completion.TrySetCanceled(cancellationToken));
        return pending.Completion.Task;
    }

    public async Task<TimeSpan> WaitForDelayAsync(TimeSpan timeout)
    {
        if (!await _delayPosted.WaitAsync(timeout).ConfigureAwait(false))
        {
            throw new TimeoutException("Timed out waiting for a Socket Mode delay.");
        }

        if (!_pending.TryPeek(out var pending))
        {
            throw new InvalidOperationException("A delay was signaled but none was queued.");
        }

        return pending.Delay;
    }

    public void CompleteNextDelay()
    {
        if (!_pending.TryDequeue(out var pending))
        {
            throw new InvalidOperationException("No pending delay to complete.");
        }

        UtcNow += pending.Delay;
        pending.Completion.TrySetResult();
    }

    public async Task CompleteDelayAsync(TimeSpan expected, TimeSpan timeout)
    {
        var start = DateTime.UtcNow;
        while (true)
        {
            foreach (var pending in _pending)
            {
                if (pending.Delay == expected)
                {
                    CompleteMatchingDelay(expected);
                    return;
                }
            }

            if (DateTime.UtcNow - start > timeout)
            {
                throw new TimeoutException($"Timed out waiting to complete delay {expected}.");
            }

            await Task.Yield();
        }
    }

    private void CompleteMatchingDelay(TimeSpan expected)
    {
        var skipped = new List<PendingDelay>();
        PendingDelay? match = null;
        while (_pending.TryDequeue(out var pending))
        {
            if (match == null && pending.Delay == expected)
            {
                match = pending;
                continue;
            }

            skipped.Add(pending);
        }

        foreach (var pending in skipped)
        {
            _pending.Enqueue(pending);
        }

        if (match == null)
        {
            throw new InvalidOperationException($"No pending delay of {expected}.");
        }

        UtcNow += match.Delay;
        match.Completion.TrySetResult();
    }

    private sealed class PendingDelay(TimeSpan delay)
    {
        public TimeSpan Delay { get; } = delay;
        public TaskCompletionSource Completion { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}

internal sealed class FixedSocketModeRandom : ISocketModeRandom
{
    public double NextDouble() => 0.5;
}

internal sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly Func<HttpRequestMessage, HttpResponseMessage> _handler;
    public List<HttpRequestMessage> Requests { get; } = [];

    public StubHttpMessageHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
    {
        _handler = handler;
    }

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        Requests.Add(Clone(request));
        return Task.FromResult(_handler(request));
    }

    private static HttpRequestMessage Clone(HttpRequestMessage request)
    {
        var clone = new HttpRequestMessage(request.Method, request.RequestUri);
        foreach (var header in request.Headers)
        {
            clone.Headers.TryAddWithoutValidation(header.Key, header.Value);
        }

        if (request.Content != null)
        {
            clone.Content = new ByteArrayContent(request.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult());
            foreach (var header in request.Content.Headers)
            {
                clone.Content.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        return clone;
    }
}

internal sealed class FakeConnectClient : ISocketModeConnectClient
{
    private readonly Queue<Func<string, string?, SocketConnectResponse>> _responses = new();
    public List<(string Region, string? ReplacesConnectionId)> Calls { get; } = [];

    public void EnqueueSuccess(string connectionHint = "session")
    {
        _responses.Enqueue((_, _) => new SocketConnectResponse
        {
            Url = "https://example.test/hub",
            AccessToken = connectionHint,
            ExpiresIn = 3600,
            ProtocolVersion = 1
        });
    }

    public void EnqueueFailure(HttpStatusCode status, TimeSpan? retryAfter = null)
    {
        _responses.Enqueue((_, _) => throw new SocketModeConnectException(status, $"HTTP {(int)status}", retryAfter));
    }

    public Task<SocketConnectResponse> ConnectAsync(string region, string? replacesConnectionId, CancellationToken cancellationToken)
    {
        Calls.Add((region, replacesConnectionId));
        if (_responses.Count == 0)
        {
            throw new InvalidOperationException("No fake connect response queued.");
        }

        return Task.FromResult(_responses.Dequeue()(region, replacesConnectionId));
    }
}

internal sealed class FakeHubConnection : ISocketModeHubConnection
{
    private Action<SocketReadyFrame>? _ready;
    private Func<SocketActivityEnvelope, Task<SocketReplyFrame>>? _activity;
    private Action<SocketClosingNotice>? _closing;
    private bool _started;

    public bool Stopped { get; private set; }
    public bool AutoReady { get; set; } = true;
    public string ConnectionId { get; set; } = "conn-1";

    public event Action<Exception?>? Closed;

    public Task StartAsync(CancellationToken cancellationToken)
    {
        _started = true;
        if (AutoReady)
        {
            FireReady();
        }

        return Task.CompletedTask;
    }

    public Task StopAsync(CancellationToken cancellationToken)
    {
        Stopped = true;
        Closed?.Invoke(null);
        return Task.CompletedTask;
    }

    public void OnSocketReady(Action<SocketReadyFrame> handler) => _ready = handler;

    public void OnActivity(Func<SocketActivityEnvelope, Task<SocketReplyFrame>> handler) => _activity = handler;

    public void OnSocketClosing(Action<SocketClosingNotice> handler) => _closing = handler;

    public void FireReady(string? connectionId = null)
    {
        _ready?.Invoke(new SocketReadyFrame
        {
            ProtocolVersion = 1,
            BotKey = "bot",
            ConnectionId = connectionId ?? ConnectionId
        });
    }

    public Task<SocketReplyFrame> DeliverAsync(SocketActivityEnvelope envelope) => _activity!(envelope);

    public void FireClosing(SocketClosingNotice notice) => _closing?.Invoke(notice);

    public void FireClosed(Exception? error = null) => Closed?.Invoke(error);

    public ValueTask DisposeAsync()
    {
        Stopped = true;
        return ValueTask.CompletedTask;
    }

    public bool Started => _started;
}

internal sealed class FakeHubFactory : ISocketModeHubConnectionFactory
{
    public List<FakeHubConnection> Created { get; } = [];
    public bool AutoReady { get; set; } = true;
    private int _nextId;

    public ISocketModeHubConnection Create(SocketConnectResponse session)
    {
        var hub = new FakeHubConnection
        {
            AutoReady = AutoReady,
            ConnectionId = $"conn-{++_nextId}"
        };
        Created.Add(hub);
        return hub;
    }
}

internal sealed class RecordingDispatcher : ISocketModeActivityDispatcher
{
    public List<SocketActivityEnvelope> Envelopes { get; } = [];
    public SocketReplyFrame Reply { get; set; } = new() { ProtocolVersion = 1, Status = 200 };

    public Task<SocketReplyFrame> DispatchAsync(SocketActivityEnvelope envelope, CancellationToken cancellationToken)
    {
        Envelopes.Add(envelope);
        Reply.EnvelopeId = envelope.EnvelopeId;
        return Task.FromResult(Reply);
    }
}
