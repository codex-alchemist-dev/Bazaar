namespace Bazaar.Server.ResourceLedger;

/// <summary>The result of a capability check. <see cref="NotRun"/> is recorded and never counted clean (doc 74 section 8.1).</summary>
public enum CheckOutcome
{
    /// <summary>Expected and actual paths agree.</summary>
    Clean,

    /// <summary>The component runs on a different path than it should.</summary>
    Drifted,

    /// <summary>The check could not run. Shown, never green.</summary>
    NotRun,
}

/// <summary>One capability finding: where the component should be and where it is.</summary>
public sealed record CapabilityFinding(
    string CheckId,
    string Subject,
    string ExpectedPath,
    string ActualPath,
    CheckOutcome Outcome,
    string Detail);

/// <summary>What a check is given when it runs.</summary>
/// <param name="Now">The time of the run.</param>
public sealed record CapabilityContext(DateTimeOffset Now);

/// <summary>
/// A comparison of an expected path with the actual path a running component takes (doc 74 section 8.1). A check is registered in the
/// change that introduces the graceful fallback it watches.
/// </summary>
public interface ICapabilityCheck
{
    /// <summary>Stable id such as <c>local.execution_provider</c>.</summary>
    string CheckId { get; }

    /// <summary>Runs the check. Null only when the check does not apply here; a check that could not run returns <see cref="CheckOutcome.NotRun"/>.</summary>
    Task<CapabilityFinding?> RunAsync(CapabilityContext context, CancellationToken ct);
}

/// <summary>Where running components report the path they actually take, for checks that cannot observe it themselves.</summary>
public interface IActualPathReporter
{
    /// <summary>Records the path a component is on, for example <c>cpu</c> for the execution provider or <c>skia</c> for the renderer.</summary>
    void Report(string checkId, string subject, string actualPath);
}
