using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.VmEnvironment;

/// <summary>
/// Operator settings for environment convergence (section <c>Bazaar:VmEnvironment</c>, docs/design/16 "Environment convergence", PROPOSED).
/// A bad value stops the host at start, never a later hire.
/// </summary>
public sealed record VmEnvironmentOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:VmEnvironment";

    /// <summary>Start a hired agent's VMs after they are created. Default true; false leaves them Stopped for the operator.</summary>
    public bool StartOnHire { get; init; } = true;

    /// <summary>Mount the agent's work share into each running VM once its guest has said Hello. Default true.</summary>
    public bool MountWorkspace { get; init; } = true;

    /// <summary>Seconds between background passes over running VMs and agents still waiting on a start or a guest (5 to 3600). Default 30.</summary>
    public int SweepSeconds { get; init; } = 30;

    /// <summary>How many passes an agent that is not settled stays on the retry list (1 to 1000). Default 40, about 20 minutes at the default sweep.</summary>
    public int MaxPasses { get; init; } = 40;

    /// <summary>Reads and checks the section.</summary>
    public static VmEnvironmentOptions Bind(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var s = configuration.GetSection(SectionName);
        var o = new VmEnvironmentOptions
        {
            StartOnHire = s.GetValue(nameof(StartOnHire), true),
            MountWorkspace = s.GetValue(nameof(MountWorkspace), true),
            SweepSeconds = s.GetValue(nameof(SweepSeconds), 30),
            MaxPasses = s.GetValue(nameof(MaxPasses), 40),
        };
        if (o.SweepSeconds is < 5 or > 3600)
            throw new InvalidOperationException($"{SectionName}:{nameof(SweepSeconds)} must be 5 to 3600.");
        if (o.MaxPasses is < 1 or > 1000)
            throw new InvalidOperationException($"{SectionName}:{nameof(MaxPasses)} must be 1 to 1000.");
        return o;
    }
}
