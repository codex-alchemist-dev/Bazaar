using Bazaar.Server.Security.KillSwitch;

namespace Bazaar.Server.AuditAnomaly.KillSwitch;

/// <summary>
/// Holds the owner's signed kill-switch release (doc 15) for the one undo request that is running, in the async flow of that
/// request. It stores nothing, and hands the release out only for the agent it was signed for.
/// </summary>
public sealed class AmbientReleaseRequestSource
{
    private readonly AsyncLocal<ContainmentReleaseRequest?> _current = new();

    /// <summary>Makes <paramref name="request"/> available to this request's restore. Dispose the result when the request is done.</summary>
    public IDisposable Present(ContainmentReleaseRequest request)
    {
        ArgumentNullException.ThrowIfNull(request);
        _current.Value = request;
        return new Scope(this);
    }

    /// <summary>The release for <paramref name="agentId"/>, or null when none was presented or it names another agent.</summary>
    public ContainmentReleaseRequest? For(string agentId) =>
        _current.Value is { } r && string.Equals(r.AgentId, agentId, StringComparison.Ordinal) ? r : null;

    private sealed class Scope(AmbientReleaseRequestSource owner) : IDisposable
    {
        public void Dispose() => owner._current.Value = null;
    }
}
