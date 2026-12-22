// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License.

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Extensions.Logging;

namespace EmptyAgent.SocketMode;

internal sealed class SocketModeRegionWorker
{
    private readonly string _region;
    private readonly ISocketModeConnectClient _connectClient;
    private readonly ISocketModeHubConnectionFactory _hubFactory;
    private readonly ISocketModeActivityDispatcher _dispatcher;
    private readonly SocketModeOptions _options;
    private readonly ISocketModeClock _clock;
    private readonly ISocketModeRandom _random;
    private readonly ILogger _logger;

    public SocketModeRegionWorker(
        string region,
        ISocketModeConnectClient connectClient,
        ISocketModeHubConnectionFactory hubFactory,
        ISocketModeActivityDispatcher dispatcher,
        SocketModeOptions options,
        ISocketModeClock clock,
        ISocketModeRandom random,
        ILogger logger)
    {
        _region = region ?? throw new ArgumentNullException(nameof(region));
        _connectClient = connectClient ?? throw new ArgumentNullException(nameof(connectClient));
        _hubFactory = hubFactory ?? throw new ArgumentNullException(nameof(hubFactory));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _random = random ?? throw new ArgumentNullException(nameof(random));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task RunAsync(CancellationToken stoppingToken)
    {
        SocketSession? socket = null;
        try
        {
            socket = await OpenWithRetryAsync(replacesConnectionId: null, stoppingToken).ConfigureAwait(false);

            while (!stoppingToken.IsCancellationRequested)
            {
                var rotateAt = socket.ExpiresAt - _options.RotateBeforeExpiry;
                var refreshDelay = rotateAt - _clock.UtcNow;
                if (refreshDelay < TimeSpan.Zero)
                {
                    refreshDelay = TimeSpan.Zero;
                }

                using var refreshCts = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                var refreshTask = _clock.DelayAsync(refreshDelay, refreshCts.Token);
                var completed = await Task.WhenAny(refreshTask, socket.Closed).ConfigureAwait(false);

                if (stoppingToken.IsCancellationRequested)
                {
                    break;
                }

                if (completed == refreshTask && !socket.Closed.IsCompleted)
                {
                    refreshCts.Cancel();
                    _logger.LogInformation("[{Region}] Rotating socket {ConnectionId} before token expiry.", _region, socket.ConnectionId);
                    var next = await OpenWithRetryAsync(socket.ConnectionId, stoppingToken).ConfigureAwait(false);
                    _ = DrainAndCloseAsync(socket, stoppingToken);
                    socket = next;
                    continue;
                }

                refreshCts.Cancel();
                var notice = socket.ClosingNotice;
                await socket.DisposeAsync().ConfigureAwait(false);
                socket = null;

                if (notice != null && !notice.Reconnect)
                {
                    if (string.Equals(notice.Code, "Replaced", StringComparison.OrdinalIgnoreCase))
                    {
                        _logger.LogInformation("[{Region}] Socket closed because it was replaced.", _region);
                        return;
                    }

                    throw new SocketModeFatalException($"[{_region}] ACS closed the socket ({notice.Code}): {notice.Reason}");
                }

                _logger.LogWarning("[{Region}] Socket closed; reconnecting.", _region);
                socket = await OpenWithRetryAsync(replacesConnectionId: null, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            _logger.LogInformation("[{Region}] Socket worker stopping.", _region);
        }
        catch (SocketModeFatalException ex)
        {
            _logger.LogError(ex, "[{Region}] Socket Mode stopped and will not retry. Fix credentials or enable Socket Mode in the bot registration, then restart.", _region);
        }
        finally
        {
            if (socket != null)
            {
                await socket.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    internal async Task<SocketSession> OpenWithRetryAsync(string? replacesConnectionId, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await OpenSocketAsync(replacesConnectionId, cancellationToken).ConfigureAwait(false);
            }
            catch (SocketModeConnectException ex) when (ex.IsFatal)
            {
                throw new SocketModeFatalException($"[{_region}] Connect failed with HTTP {(int)ex.StatusCode}. Retrying will not help.", ex);
            }
            catch (SocketModeFatalException)
            {
                throw;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                var retryAfter = (ex as SocketModeConnectException)?.RetryAfter;
                var delay = retryAfter ?? BackoffDelay(attempt);
                _logger.LogWarning(ex, "[{Region}] Socket open failed (attempt {Attempt}); retrying in {Delay}.", _region, attempt + 1, delay);
                await _clock.DelayAsync(delay, cancellationToken).ConfigureAwait(false);
            }
        }
    }

    internal async Task<SocketSession> OpenSocketAsync(string? replacesConnectionId, CancellationToken cancellationToken)
    {
        var session = await _connectClient.ConnectAsync(_region, replacesConnectionId, cancellationToken).ConfigureAwait(false);
        var hub = _hubFactory.Create(session);
        var ready = new TaskCompletionSource<SocketReadyFrame>(TaskCreationOptions.RunContinuationsAsynchronously);
        var closed = new TaskCompletionSource<Exception?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var inFlight = 0;
        SocketClosingNotice? closingNotice = null;

        hub.OnSocketReady(frame => ready.TrySetResult(frame));
        hub.OnSocketClosing(notice =>
        {
            closingNotice = notice;
            _logger.LogInformation("[{Region}] ACS is closing the socket: {Code} {Reason}", _region, notice?.Code, notice?.Reason);
        });
        hub.Closed += error => closed.TrySetResult(error);
        hub.OnActivity(async envelope =>
        {
            Interlocked.Increment(ref inFlight);
            try
            {
                return await _dispatcher.DispatchAsync(envelope, cancellationToken).ConfigureAwait(false);
            }
            finally
            {
                Interlocked.Decrement(ref inFlight);
            }
        });

        try
        {
            await hub.StartAsync(cancellationToken).ConfigureAwait(false);

            if (!ready.Task.IsCompleted)
            {
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                var timeoutTask = _clock.DelayAsync(_options.SocketReadyTimeout, timeoutCts.Token);
                var winner = await Task.WhenAny(ready.Task, timeoutTask, closed.Task).ConfigureAwait(false);
                timeoutCts.Cancel();

                if (winner != ready.Task)
                {
                    await hub.StopAsync(CancellationToken.None).ConfigureAwait(false);
                    await hub.DisposeAsync().ConfigureAwait(false);
                    if (winner == closed.Task)
                    {
                        throw new InvalidOperationException($"[{_region}] Socket closed before SocketReady.");
                    }

                    throw new SocketModeReadyTimeoutException(_region, _options.SocketReadyTimeout);
                }
            }

            if (string.IsNullOrWhiteSpace(ready.Task.Result?.ConnectionId))
            {
                await hub.StopAsync(CancellationToken.None).ConfigureAwait(false);
                await hub.DisposeAsync().ConfigureAwait(false);
                throw new SocketModeReadyTimeoutException(_region, _options.SocketReadyTimeout);
            }

            var expiresIn = session.ExpiresIn > 0 ? session.ExpiresIn : 3600;
            return new SocketSession(
                hub,
                ready.Task.Result!.ConnectionId!,
                _clock.UtcNow.AddSeconds(expiresIn),
                closed.Task,
                () => Volatile.Read(ref inFlight),
                () => closingNotice);
        }
        catch
        {
            await hub.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    internal async Task DrainAndCloseAsync(SocketSession socket, CancellationToken cancellationToken)
    {
        try
        {
            await _clock.DelayAsync(_options.DrainDelay, cancellationToken).ConfigureAwait(false);
            var giveUpAt = _clock.UtcNow + _options.DrainInFlightTimeout;
            while (socket.InFlight() > 0 && _clock.UtcNow < giveUpAt && !cancellationToken.IsCancellationRequested)
            {
                await _clock.DelayAsync(TimeSpan.FromMilliseconds(250), cancellationToken).ConfigureAwait(false);
            }

            await socket.DisposeAsync().ConfigureAwait(false);
            _logger.LogInformation("[{Region}] Closed replaced socket {ConnectionId}.", _region, socket.ConnectionId);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await socket.DisposeAsync().ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "[{Region}] Failed while draining replaced socket {ConnectionId}.", _region, socket.ConnectionId);
        }
    }

    internal TimeSpan BackoffDelay(int attempt)
    {
        var baseMs = Math.Min(1000 * Math.Pow(2, attempt), 15_000);
        var jitter = 0.8 + (_random.NextDouble() * 0.4);
        return TimeSpan.FromMilliseconds(baseMs * jitter);
    }

    internal sealed class SocketSession : IAsyncDisposable
    {
        private readonly ISocketModeHubConnection _hub;
        private readonly Func<SocketClosingNotice?> _closingNotice;
        private int _disposed;

        public SocketSession(
            ISocketModeHubConnection hub,
            string connectionId,
            DateTimeOffset expiresAt,
            Task<Exception?> closed,
            Func<int> inFlight,
            Func<SocketClosingNotice?> closingNotice)
        {
            _hub = hub;
            ConnectionId = connectionId;
            ExpiresAt = expiresAt;
            Closed = closed;
            InFlight = inFlight;
            _closingNotice = closingNotice;
        }

        public string ConnectionId { get; }

        public DateTimeOffset ExpiresAt { get; }

        public Task<Exception?> Closed { get; }

        public Func<int> InFlight { get; }

        public SocketClosingNotice? ClosingNotice => _closingNotice();

        public async ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 1)
            {
                return;
            }

            try
            {
                await _hub.StopAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch
            {
                // Best-effort shutdown.
            }

            await _hub.DisposeAsync().ConfigureAwait(false);
        }
    }
}
