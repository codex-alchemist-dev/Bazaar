using Bazaar.Server.Agents.Turns;

namespace Bazaar.Testing.Kit.StatelessResume;

/// <summary>
/// Counts every step boundary the runner reaches and, when <c>killAt</c> is set, kills the run at that one (zero based) by throwing
/// <see cref="TurnProcessKilledException"/>, which the runner does not treat as a failure. With <c>killAt</c> null it only records.
/// </summary>
public sealed class BoundaryFaultInjector(int? killAt = null) : ITurnFaultInjector
{
    private readonly List<TurnBoundary> _seen = [];

    /// <summary>The boundaries reached so far, in order.</summary>
    public IReadOnlyList<TurnBoundary> Seen => _seen;

    /// <summary>The boundary the run was killed at, or null when it was not.</summary>
    public TurnBoundary? Killed { get; private set; }

    /// <inheritdoc />
    public ValueTask AtBoundaryAsync(TurnBoundary boundary, CancellationToken cancellationToken)
    {
        _seen.Add(boundary);
        if (killAt == _seen.Count - 1)
        {
            Killed = boundary;
            throw new TurnProcessKilledException($"Simulated kill at boundary {killAt} ({boundary.Kind} {boundary.Point}).") { Boundary = boundary };
        }

        return ValueTask.CompletedTask;
    }
}
