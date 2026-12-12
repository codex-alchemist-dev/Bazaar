using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.WhatIf.Harness;

/// <summary>
/// Settings of the sandbox harness (<c>Bazaar:WhatIf:Harness</c>, docs/design/26 "What If production bindings"). Every limit has a safe shipped
/// default; the source repository and the model list have none, so an install that sets neither runs no branch.
/// </summary>
public sealed record WhatIfHarnessSettings
{
    /// <summary>The configuration section.</summary>
    public const string Section = "Bazaar:WhatIf:Harness";

    /// <summary>The system agent the harness calls the gateway as. It names no agent row.</summary>
    public const string SystemAgentId = "bazaar-what-if";

    /// <summary>The host path of the repository checked out into every sandbox. Empty means no branch can start.</summary>
    public string SourceRepoPath { get; init; } = "";

    /// <summary>Provider-qualified model ids or route names the system agent may use (the policy whitelist). Empty means no policy and no run.</summary>
    public IReadOnlyList<string> Models { get; init; } = [];

    /// <summary>The model or route used for every call. Empty means the first of <see cref="Models"/>.</summary>
    public string Route { get; init; } = "";

    /// <summary>Most model calls for one task.</summary>
    public int MaxTurns { get; init; } = 24;

    /// <summary>Output token cap of one model call.</summary>
    public int MaxOutputTokens { get; init; } = 4096;

    /// <summary>Limit for one tool call in the guest.</summary>
    public TimeSpan ToolTimeout { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Limit for one whole task.</summary>
    public TimeSpan TaskTimeout { get; init; } = TimeSpan.FromMinutes(30);

    /// <summary>Limit for the host and guest git commands of workspace preparation.</summary>
    public TimeSpan GitTimeout { get; init; } = TimeSpan.FromMinutes(2);

    /// <summary>Largest source bundle put into a guest.</summary>
    public long BundleMaxBytes { get; init; } = 256L * 1024 * 1024;

    /// <summary>Largest output or file text returned to the model by one tool call.</summary>
    public int MaxToolChars { get; init; } = 32 * 1024;

    /// <summary>Largest diff text given to the reviewer.</summary>
    public int MaxReviewChars { get; init; } = 64 * 1024;

    /// <summary>The guest path of the repository checkout. Read from <c>Bazaar:WhatIf:Host:RepoPath</c>, the same key the VM host uses.</summary>
    public string RepoPath { get; init; } = "/work/repo";

    /// <summary>The model or route to call, or null when none is configured.</summary>
    public string? EffectiveRoute => Route.Length > 0 ? Route : Models.Count > 0 ? Models[0] : null;

    /// <summary>Reads the settings from configuration. A malformed number or time falls back to the default.</summary>
    public static WhatIfHarnessSettings From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var d = new WhatIfHarnessSettings();
        var s = configuration.GetSection(Section);
        return new WhatIfHarnessSettings
        {
            SourceRepoPath = s["SourceRepoPath"] ?? d.SourceRepoPath,
            Models = [.. s.GetSection("Models").GetChildren().Select(c => c.Value).OfType<string>().Where(v => v.Length > 0)],
            Route = s["Route"] ?? d.Route,
            MaxTurns = Positive(s["MaxTurns"], d.MaxTurns),
            MaxOutputTokens = Positive(s["MaxOutputTokens"], d.MaxOutputTokens),
            ToolTimeout = Span(s["ToolTimeout"], d.ToolTimeout),
            TaskTimeout = Span(s["TaskTimeout"], d.TaskTimeout),
            GitTimeout = Span(s["GitTimeout"], d.GitTimeout),
            BundleMaxBytes = long.TryParse(s["BundleMaxBytes"], out var b) && b > 0 ? b : d.BundleMaxBytes,
            MaxToolChars = Positive(s["MaxToolChars"], d.MaxToolChars),
            MaxReviewChars = Positive(s["MaxReviewChars"], d.MaxReviewChars),
            RepoPath = ValidRepoPath(configuration["Bazaar:WhatIf:Host:RepoPath"]) ?? d.RepoPath,
        };
    }

    private static int Positive(string? text, int fallback) => int.TryParse(text, out var v) && v > 0 ? v : fallback;

    private static TimeSpan Span(string? text, TimeSpan fallback) =>
        TimeSpan.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var v) && v > TimeSpan.Zero ? v : fallback;

    private static string? ValidRepoPath(string? path) =>
        path is { Length: > 1 } && path.StartsWith('/') && !path.Contains("..", StringComparison.Ordinal) && !path.Contains('\\', StringComparison.Ordinal)
            ? path.TrimEnd('/')
            : null;
}
