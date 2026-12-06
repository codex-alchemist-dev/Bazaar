namespace Bazaar.Server.Status;

/// <summary>Start facts the status listener reads: when the host started, whether its startup sequence finished, and how long it has run.</summary>
public interface IHostStartState
{
    DateTimeOffset StartedAt { get; }

    /// <summary>True once the startup sequence (lock, schema check, provider probe) has completed.</summary>
    bool Started { get; }

    TimeSpan Uptime { get; }
}

public sealed record ReadinessResult(string Name, bool Ok, string? Detail = null);

/// <summary>One condition behind <c>/health/ready</c> (doc 03). Checks must be quick and never include secret values in <see cref="ReadinessResult.Detail"/>.</summary>
public interface IReadinessCheck
{
    string Name { get; }

    Task<ReadinessResult> CheckAsync(CancellationToken ct);
}
