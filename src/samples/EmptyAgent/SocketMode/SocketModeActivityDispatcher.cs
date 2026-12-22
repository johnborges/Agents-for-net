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
    private readonly ISocketModeClock _clock;
    private readonly ILogger<SocketModeActivityDispatcher> _logger;

    public SocketModeActivityDispatcher(
        IServiceScopeFactory scopeFactory,
        SocketModeCredentials credentials,
        ISocketModeClock clock,
        ILogger<SocketModeActivityDispatcher> logger)
    {
        _scopeFactory = scopeFactory ?? throw new ArgumentNullException(nameof(scopeFactory));
        _credentials = credentials ?? throw new ArgumentNullException(nameof(credentials));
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

            var invokeResponse = await adapter.ProcessActivityAsync(identity, activity, agent.OnTurnAsync, cancellationToken).ConfigureAwait(false);
            var isInvoke = string.Equals(envelope.Type, "invoke", StringComparison.OrdinalIgnoreCase)
                || string.Equals(activity.Type, ActivityTypes.Invoke, StringComparison.OrdinalIgnoreCase);

            if (isInvoke)
            {
                var status = invokeResponse?.Status ?? 200;
                return Reply(envelope, status, invokeResponse?.Body, recvAt);
            }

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

    private static Activity DeserializeActivity(JsonElement payload)
    {
        if (payload.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return null;
        }

        return ProtocolJsonSerializer.ToObject<Activity>(payload);
    }

    private SocketReplyFrame Reply(SocketActivityEnvelope envelope, int status, object body, long recvAt)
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
