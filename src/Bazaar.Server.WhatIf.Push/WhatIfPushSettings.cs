using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.WhatIf.Push;

/// <summary>Settings of the sandbox ref pusher (<c>Bazaar:WhatIf:Push</c>, docs/design/26 "What If production bindings").</summary>
public sealed record WhatIfPushSettings
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Bazaar:WhatIf:Push";

    /// <summary>The host directory of the dedicated push checkout. Created on first use. Empty means nothing can be pushed.</summary>
    public string CheckoutPath { get; init; } = "";

    /// <summary>The remote the sandbox refs are pushed to (the forge URL). Empty means nothing can be pushed.</summary>
    public string RemoteUrl { get; init; } = "";

    /// <summary>The forge provider id the credential source leases for, such as <c>github</c>.</summary>
    public string Provider { get; init; } = "github";

    /// <summary>The repository's full name on the forge, such as <c>owner/name</c>.</summary>
    public string Repository { get; init; } = "";

    /// <summary>Limit for each host git command.</summary>
    public TimeSpan GitTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>True when every value a push needs is set.</summary>
    public bool IsComplete => CheckoutPath.Length > 0 && RemoteUrl.Length > 0 && Provider.Length > 0 && Repository.Contains('/', StringComparison.Ordinal);

    /// <summary>Reads the settings. A malformed time falls back to the default.</summary>
    public static WhatIfPushSettings From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var d = new WhatIfPushSettings();
        var s = configuration.GetSection(Section);
        return new WhatIfPushSettings
        {
            CheckoutPath = s["CheckoutPath"] ?? d.CheckoutPath,
            RemoteUrl = s["RemoteUrl"] ?? d.RemoteUrl,
            Provider = s["Provider"] ?? d.Provider,
            Repository = s["Repository"] ?? d.Repository,
            GitTimeout = TimeSpan.TryParse(s["GitTimeout"], System.Globalization.CultureInfo.InvariantCulture, out var t) && t > TimeSpan.Zero ? t : d.GitTimeout,
        };
    }
}
