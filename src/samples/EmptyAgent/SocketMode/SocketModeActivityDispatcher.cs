// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License.

using System;
using System.Security.Claims;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Agents.Authentication;
using Microsoft.Agents.Builder;
using Microsoft.Agents.Core.Models;
using Microsoft.Agents.Core.Serialization;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace EmptyAgent.SocketMode;

internal interface ISocketModeActivityDispatcher
{
    Task<SocketReplyFrame> DispatchAsync(SocketActivityEnvelope envelope, CancellationToken cancellationToken);
}

internal sealed class SocketModeActivityDispatcher : ISocketModeActivityDispatcher
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly SocketModeCredentials _credentials;
    private readonly SocketModeOptions _options;
    private readonly ISocketModeClock _clock;
    private readonly ILogger<SocketModeActivityDispatcher> _logger;

    public SocketModeActivityDispatcher(
        IServiceScopeFactory scopeFactory,
        SocketModeCredentials credentials,
        SocketModeOptions options,
        ISocketModeClock clock,
        ILogger<SocketModeActivityDispatcher> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public async Task<SocketReplyFrame> DispatchAsync(SocketActivityEnvelope envelope, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(envelope);

        var recvAt = _clock.UtcNow.ToUnixTimeMilliseconds();
        try
        {
            var activity = DeserializeActivity(envelope.Payload);
            if (activity == null)
            {
                return Reply(envelope, 400, null, recvAt);
            }

            using var scope = _scopeFactory.CreateScope();
            var adapter = scope.ServiceProvider.GetRequiredService<IChannelAdapter>();
            var agent = scope.ServiceProvider.GetRequiredService<IAgent>();
            var identity = CreateSocketIdentity(_credentials.ClientId);
            var isInvoke = string.Equals(envelope.Type, "invoke", StringComparison.OrdinalIgnoreCase)
                || string.Equals(activity.Type, ActivityTypes.Invoke, StringComparison.OrdinalIgnoreCase);

            InvokeResponse? invokeResponse;
            if (isInvoke)
            {
                invokeResponse = await ProcessInvokeAsync(adapter, agent, identity, activity, envelope, cancellationToken).ConfigureAwait(false);
                if (invokeResponse == null)
                {
                    return Reply(envelope, 500, null, recvAt);
                }

                return Reply(envelope, invokeResponse.Status ?? 200, invokeResponse.Body, recvAt);
            }

            await adapter.ProcessActivityAsync(identity, activity, agent.OnTurnAsync, cancellationToken).ConfigureAwait(false);
            return Reply(envelope, 200, null, recvAt);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to process socket activity envelope {EnvelopeId} (cv={Cv}).", envelope.EnvelopeId, envelope.Cv);
            return Reply(envelope, 500, null, recvAt);
        }
    }

    internal static ClaimsIdentity CreateSocketIdentity(string clientId)
    {
        return new ClaimsIdentity(
        [
            new Claim(AuthenticationConstants.AudienceClaim, AuthenticationConstants.BotFrameworkTokenIssuer),
            new Claim(AuthenticationConstants.VersionClaim, "1.0"),
            new Claim(AuthenticationConstants.AppIdClaim, clientId)
        ], authenticationType: "SocketMode");
    }

    private async Task<InvokeResponse?> ProcessInvokeAsync(
        IChannelAdapter adapter,
        IAgent agent,
        ClaimsIdentity identity,
        Activity activity,
        SocketActivityEnvelope envelope,
        CancellationToken cancellationToken)
    {
        var timeout = ResolveInvokeTimeout(envelope);
        using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var processTask = adapter.ProcessActivityAsync(identity, activity, agent.OnTurnAsync, timeoutCts.Token);
        var timeoutTask = _clock.DelayAsync(timeout, timeoutCts.Token);
        var winner = await Task.WhenAny(processTask, timeoutTask).ConfigureAwait(false);
        timeoutCts.Cancel();

        if (winner != processTask)
        {
            _logger.LogWarning("Invoke envelope {EnvelopeId} exceeded the {Timeout} handling deadline.", envelope.EnvelopeId, timeout);
            return null;
        }

        return await processTask.ConfigureAwait(false);
    }

    private TimeSpan ResolveInvokeTimeout(SocketActivityEnvelope envelope)
    {
        var timeout = _options.InvokeTimeout > TimeSpan.Zero ? _options.InvokeTimeout : TimeSpan.FromSeconds(25);
        if (envelope.DeadlineMs > 0)
        {
            var deadline = TimeSpan.FromMilliseconds(envelope.DeadlineMs);
            if (deadline < timeout)
            {
                timeout = deadline;
            }
        }

        return timeout;
    }

    private static Activity? DeserializeActivity(JsonElement payload)
    {
        if (payload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return null;
        }

        return ProtocolJsonSerializer.ToObject<Activity>(payload);
    }

    private SocketReplyFrame Reply(SocketActivityEnvelope envelope, int status, object? body, long recvAt)
    {
        return new SocketReplyFrame
        {
            ProtocolVersion = 1,
            EnvelopeId = envelope.EnvelopeId,
            Status = status,
            Body = body,
            RecvAt = recvAt,
            Ts = _clock.UtcNow.ToUnixTimeMilliseconds()
        };
    }
}
