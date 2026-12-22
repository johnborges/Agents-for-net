// Copyright (c) Microsoft Corporation. All rights reserved.
// Licensed under the MIT License.

using System;

namespace EmptyAgent.SocketMode;

/// <summary>
/// Opt-in Teams Socket Mode settings. HTTP delivery remains the default when <see cref="Enabled"/> is false.
/// </summary>
internal sealed class SocketModeOptions
{
    public const string SectionName = "SocketMode";

    public bool Enabled { get; set; }

    public string[] Regions { get; set; } = ["amer", "emea", "apac"];

    public string? ClientId { get; set; }

    public string? ClientSecret { get; set; }

    public string? TenantId { get; set; }

    /// <summary>
    /// Connect URL format. <c>{0}</c> is replaced with the region name.
    /// </summary>
    public string ConnectUrlFormat { get; set; } = "https://{0}.botapi.skype.com/v3/websockets/connect";

    public string TokenAuthorityFormat { get; set; } = "https://login.microsoftonline.com/{0}/oauth2/v2.0/token";

    public TimeSpan SocketReadyTimeout { get; set; } = TimeSpan.FromSeconds(30);

    public TimeSpan RotateBeforeExpiry { get; set; } = TimeSpan.FromSeconds(60);

    public TimeSpan DrainDelay { get; set; } = TimeSpan.FromSeconds(5);

    public TimeSpan DrainInFlightTimeout { get; set; } = TimeSpan.FromSeconds(25);

    public TimeSpan TokenRefreshSkew { get; set; } = TimeSpan.FromMinutes(5);

    public TimeSpan InvokeTimeout { get; set; } = TimeSpan.FromSeconds(25);
}
