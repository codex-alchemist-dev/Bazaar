namespace Bazaar.Resilience;

/// <summary>The state of one breaker, for the status panel and the dashboard.</summary>
/// <param name="Client">The client name.</param>
/// <param name="Upstream">The host and port the breaker guards.</param>
/// <param name="State">Closed, Open or HalfOpen.</param>
/// <param name="OpenUntil">When an open breaker lets a probe through, or null.</param>
public sealed record HttpBreakerSnapshot(string Client, string Upstream, string State, DateTimeOffset? OpenUntil);

/// <summary>Read-only view of the resilience layer. Absent when the module is not installed; readers must cope with that.</summary>
public interface IHttpResilienceState
{
    /// <summary>The breakers that have seen at least one call.</summary>
    IReadOnlyList<HttpBreakerSnapshot> Breakers();
}
