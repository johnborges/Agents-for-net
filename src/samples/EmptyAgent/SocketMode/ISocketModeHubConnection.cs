// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License.

using System;
using System.Threading;
using System.Threading.Tasks;

namespace EmptyAgent.SocketMode;

internal interface ISocketModeHubConnection : IAsyncDisposable
{
    Task StartAsync(CancellationToken cancellationToken);

    Task StopAsync(CancellationToken cancellationToken);

    void OnSocketReady(Action<SocketReadyFrame> handler);

    void OnActivity(Func<SocketActivityEnvelope, Task<SocketReplyFrame>> handler);

    void OnSocketClosing(Action<SocketClosingNotice> handler);

    event Action<Exception?> Closed;
}

internal interface ISocketModeHubConnectionFactory
{
    ISocketModeHubConnection Create(SocketConnectResponse session);
}
