// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License.

using System;
using Microsoft.Extensions.Configuration;

namespace EmptyAgent.SocketMode;

internal sealed class SocketModeCredentials
{
    public required string ClientId { get; init; }

    public required string ClientSecret { get; init; }

    public required string TenantId { get; init; }

    public static SocketModeCredentials Resolve(IConfiguration configuration, SocketModeOptions? options)
    {
        ArgumentNullException.ThrowIfNull(configuration);

        var clientId = FirstNonEmpty(
            options?.ClientId,
            configuration["SocketMode:ClientId"],
            configuration["Connections:ServiceConnection:Settings:ClientId"]);

        var clientSecret = FirstNonEmpty(
            options?.ClientSecret,
            configuration["SocketMode:ClientSecret"],
            configuration["Connections:ServiceConnection:Settings:ClientSecret"]);

        var tenantId = FirstNonEmpty(
            options?.TenantId,
            configuration["SocketMode:TenantId"],
            configuration["Connections:ServiceConnection:Settings:TenantId"],
            TenantIdFromAuthority(configuration["Connections:ServiceConnection:Settings:AuthorityEndpoint"]));

        if (string.IsNullOrWhiteSpace(clientId) || IsPlaceholder(clientId))
        {
            throw new InvalidOperationException("Socket Mode requires ClientId from SocketMode or Connections:ServiceConnection:Settings.");
        }

        if (string.IsNullOrWhiteSpace(clientSecret) || IsPlaceholder(clientSecret))
        {
            throw new InvalidOperationException("Socket Mode requires ClientSecret from configuration, environment variables, or dotnet user-secrets.");
        }

        if (string.IsNullOrWhiteSpace(tenantId) || IsPlaceholder(tenantId))
        {
            throw new InvalidOperationException("Socket Mode requires TenantId from SocketMode, Connections:ServiceConnection:Settings, or AuthorityEndpoint.");
        }

        return new SocketModeCredentials
        {
            ClientId = clientId,
            ClientSecret = clientSecret,
            TenantId = tenantId
        };
    }

    private static string? FirstNonEmpty(params string?[] values)
    {
        foreach (var value in values)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                return value.Trim();
            }
        }

        return null;
    }

    private static string? TenantIdFromAuthority(string? authority)
    {
        if (string.IsNullOrWhiteSpace(authority))
        {
            return null;
        }

        if (!Uri.TryCreate(authority, UriKind.Absolute, out var uri))
        {
            return null;
        }

        var segments = uri.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries);
        return segments.Length > 0 ? segments[0] : null;
    }

    private static bool IsPlaceholder(string value)
    {
        return value.Contains("{{", StringComparison.Ordinal)
            || value.Contains("<<", StringComparison.Ordinal)
            || string.Equals(value, "00000000-0000-0000-0000-000000000000", StringComparison.OrdinalIgnoreCase);
    }
}
