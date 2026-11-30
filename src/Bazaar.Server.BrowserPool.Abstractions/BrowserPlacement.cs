namespace Bazaar.Server.BrowserPool.Abstractions;

/// <summary>
/// Where anonymous (credential-free) browsers run (docs/design/59, section 7, DECIDED 2026-11-19). There is no host value:
/// "Host placement (B) is not offered."
/// </summary>
public enum BrowserPlacement
{
    /// <summary>In the agent's own VM. The shared pool opens nothing.</summary>
    AgentVm = 0,

    /// <summary>In the shared browser pool VM (the default).</summary>
    PoolVm = 1,
}

/// <summary>Reads the current <c>browser.placement.anonymous</c> setting. The pool asks on every open.</summary>
public interface IBrowserPlacementSource
{
    /// <summary>The current placement of anonymous browsers. A throw is treated as a refusal (fail closed).</summary>
    ValueTask<BrowserPlacement> GetAnonymousAsync(CancellationToken ct);
}

/// <summary>A fixed placement, used until a settings-backed source is registered.</summary>
/// <param name="Placement">The placement to report.</param>
public sealed record FixedBrowserPlacementSource(BrowserPlacement Placement) : IBrowserPlacementSource
{
    /// <inheritdoc />
    public ValueTask<BrowserPlacement> GetAnonymousAsync(CancellationToken ct) => ValueTask.FromResult(Placement);
}

/// <summary>
/// Proves the process that launches browsers runs inside the pool VM and not on the server host (doc 59 section 7: host placement
/// is not offered). A host with no proof must not start a browser.
/// </summary>
public interface IPoolVmAttestation
{
    /// <summary>Null when the process is attested to be in the pool VM; otherwise a short reason, which refuses the launch.</summary>
    string? Problem();
}
