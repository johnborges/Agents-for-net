// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License.

using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace EmptyAgent.SocketMode;

internal sealed class SocketConnectResponse
{
    [JsonPropertyName("url")]
    public string? Url { get; set; }

    [JsonPropertyName("accessToken")]
    public string? AccessToken { get; set; }

    [JsonPropertyName("expiresIn")]
    public int ExpiresIn { get; set; }

    [JsonPropertyName("protocolVersion")]
    public int ProtocolVersion { get; set; }
}

internal sealed class SocketReadyFrame
{
    [JsonPropertyName("protocolVersion")]
    public int ProtocolVersion { get; set; }

    [JsonPropertyName("botKey")]
    public string? BotKey { get; set; }

    [JsonPropertyName("connectionId")]
    public string? ConnectionId { get; set; }
}

internal sealed class SocketActivityEnvelope
{
    [JsonPropertyName("protocolVersion")]
    public int ProtocolVersion { get; set; }

    [JsonPropertyName("type")]
    public string? Type { get; set; }

    [JsonPropertyName("envelopeId")]
    public string? EnvelopeId { get; set; }

    [JsonPropertyName("botKey")]
    public string? BotKey { get; set; }

    [JsonPropertyName("cv")]
    public string? Cv { get; set; }

    [JsonPropertyName("deadlineMs")]
    public int DeadlineMs { get; set; }

    [JsonPropertyName("ackRequired")]
    public bool? AckRequired { get; set; }

    [JsonPropertyName("headers")]
    public Dictionary<string, string[]>? Headers { get; set; }

    [JsonPropertyName("payload")]
    public JsonElement Payload { get; set; }
}

internal sealed class SocketReplyFrame
{
    [JsonPropertyName("protocolVersion")]
    public int ProtocolVersion { get; set; } = 1;

    [JsonPropertyName("envelopeId")]
    public string? EnvelopeId { get; set; }

    [JsonPropertyName("status")]
    public int Status { get; set; }

    [JsonPropertyName("body")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public object? Body { get; set; }

    [JsonPropertyName("botKey")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? BotKey { get; set; }

    [JsonPropertyName("recvAt")]
    public long RecvAt { get; set; }

    [JsonPropertyName("ts")]
    public long Ts { get; set; }
}

internal sealed class SocketClosingNotice
{
    [JsonPropertyName("protocolVersion")]
    public int ProtocolVersion { get; set; }

    [JsonPropertyName("botKey")]
    public string? BotKey { get; set; }

    [JsonPropertyName("connectionId")]
    public string? ConnectionId { get; set; }

    [JsonPropertyName("code")]
    public string? Code { get; set; }

    [JsonPropertyName("reason")]
    public string? Reason { get; set; }

    [JsonPropertyName("reconnect")]
    public bool Reconnect { get; set; }
}

internal sealed class SocketTokenResponse
{
    [JsonPropertyName("access_token")]
    public string? AccessToken { get; set; }

    [JsonPropertyName("expires_in")]
    public int ExpiresIn { get; set; }
}
