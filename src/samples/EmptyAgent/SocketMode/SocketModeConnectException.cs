// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License.

using System;
using System.Net;

namespace EmptyAgent.SocketMode;

internal sealed class SocketModeConnectException : Exception
{
    public SocketModeConnectException(HttpStatusCode statusCode, string message, TimeSpan? retryAfter = null, Exception? innerException = null)
        : base(message, innerException)
    {
        StatusCode = statusCode;
        RetryAfter = retryAfter;
    }

    public HttpStatusCode StatusCode { get; }

    public TimeSpan? RetryAfter { get; }

    public bool IsFatal => StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden;
}

internal sealed class SocketModeFatalException : Exception
{
    public SocketModeFatalException(string message, Exception? innerException = null)
        : base(message, innerException)
    {
    }
}

internal sealed class SocketModeReadyTimeoutException : Exception
{
    public SocketModeReadyTimeoutException(string region, TimeSpan timeout)
        : base($"SocketReady was not received for region '{region}' within {timeout.TotalSeconds:0.###} seconds.")
    {
        Region = region;
        Timeout = timeout;
    }

    public string Region { get; }

    public TimeSpan Timeout { get; }
}
