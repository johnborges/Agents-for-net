// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License.

using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.SignalR.Client;
using Microsoft.Extensions.DependencyInjection;

namespace EmptyAgent.SocketMode;

internal sealed class SignalRSocketModeHubConnectionFactory : ISocketModeHubConnectionFactory
{
    public ISocketModeHubConnection Create(SocketConnectResponse session)
    {
        return new SignalRSocketModeHubConnection(session);
    }
}

internal sealed class SignalRSocketModeHubConnection : ISocketModeHubConnection
{
    private readonly HubConnection _connection;

    public SignalRSocketModeHubConnection(SocketConnectResponse session)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentException.ThrowIfNullOrWhiteSpace(session.Url);

        _connection = new HubConnectionBuilder()
            .WithUrl(session.Url, options =>
            {
                options.AccessTokenProvider = () => Task.FromResult(session.AccessToken);
            })
            .AddJsonProtocol()
            .Build();

        _connection.Closed += error =>
        {
            Closed?.Invoke(error);
            return Task.CompletedTask;
        };
    }

    public event Action<Exception?>? Closed;

    public Task StartAsync(CancellationToken cancellationToken) => _connection.StartAsync(cancellationToken);

    public Task StopAsync(CancellationToken cancellationToken) => _connection.StopAsync(cancellationToken);

    public void OnSocketReady(Action<SocketReadyFrame> handler)
    {
        _connection.On("SocketReady", handler);
    }

    public void OnActivity(Func<SocketActivityEnvelope, Task<SocketReplyFrame>> handler)
    {
        _connection.On("Activity", handler);
    }

    public void OnSocketClosing(Action<SocketClosingNotice> handler)
    {
        _connection.On("SocketClosing", handler);
    }

    public ValueTask DisposeAsync() => _connection.DisposeAsync();
}
