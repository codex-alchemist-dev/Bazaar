using Bazaar.Server.Processes;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.CompanyBuild;

/// <summary>
/// The limits of the company build's child processes (weekly audit 2026-12-14, W7; docs/design/16 "Bounded host commands"; docs/design/37 section 4a).
/// The operator sets the time limits in <c>Bazaar:CompanyBuild:Build:Timeout</c> (the publish of one client, default 30 minutes) and
/// <c>Bazaar:CompanyBuild:Package:Timeout</c> (one installer script, default 60 minutes), as a time span (<c>00:45:00</c>) or whole seconds.
/// A missing, unreadable or non-positive value keeps the default, so there is never "no limit". Each stream keeps at most 8 Mi characters.
/// </summary>
/// <param name="Build">The limits of one publish.</param>
/// <param name="Package">The limits of one packaging script.</param>
public sealed record CompanyBuildProcessLimits(BoundedProcessOptions Build, BoundedProcessOptions Package)
{
    /// <summary>The per-stream output cap of every company build child process.</summary>
    public const int DefaultMaxOutputChars = 8 * 1024 * 1024;

    /// <summary>The shipped limits, used when no operator setting is given.</summary>
    public static CompanyBuildProcessLimits Defaults { get; } = new(
        new BoundedProcessOptions(TimeSpan.FromMinutes(30), DefaultMaxOutputChars),
        new BoundedProcessOptions(TimeSpan.FromMinutes(60), DefaultMaxOutputChars));

    /// <summary>Reads the operator's limits from <c>Bazaar:CompanyBuild</c>; a bad value keeps the shipped default.</summary>
    public static CompanyBuildProcessLimits FromConfiguration(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection("Bazaar:CompanyBuild");
        return new CompanyBuildProcessLimits(
            BoundedProcessOptions.FromSettings(section["Build:Timeout"], null, Defaults.Build).Validated(),
            BoundedProcessOptions.FromSettings(section["Package:Timeout"], null, Defaults.Package).Validated());
    }
}
