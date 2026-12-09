using Bazaar.Degradation;

namespace Bazaar.Server.CredentialBroker.Wag;

/// <summary>
/// What the owner-approved WAG grant of one agent allows (doc 97 items 3 and 4, doc 48 section 10 "Grant shape"): the authorization server, its
/// token endpoint, and the resources and scopes the broker may ask for, never wider. Kept in the module's own table, joined to the base
/// grant by grant id.
/// </summary>
/// <param name="AsIssuer">The AS issuer identifier (https); the <c>aud</c> of the assertion.</param>
/// <param name="TokenEndpoint">The AS token endpoint. https, except loopback http when <see cref="WagOptions.AllowLoopbackHttp"/> is on.</param>
/// <param name="Resources">The RFC 8707 resources a lease may name.</param>
/// <param name="Scopes">The scopes a lease may ask for and the scopes used when it names none.</param>
/// <param name="IncludeNickname">Allows <c>nickname</c> in the assertion; the module option must also allow it.</param>
/// <param name="IncludeRoles">Allows <c>roles</c> in the assertion; the module option must also allow it.</param>
public sealed record WagGrantDetail(
    string AsIssuer,
    Uri TokenEndpoint,
    IReadOnlyList<string> Resources,
    IReadOnlyList<string> Scopes,
    bool IncludeNickname = false,
    bool IncludeRoles = false);

/// <summary>
/// The WAG grant detail per grant id. Reads go through the active base grant of the agent and service, so a revoked base grant has no detail.
/// A store that cannot answer throws, and the handler refuses (fail closed).
/// </summary>
public interface IWagGrantStore
{
    /// <summary>The detail of the agent's active grant for the service, or null when there is none.</summary>
    Task<WagGrantDetail?> GetAsync(string agentId, string service, CancellationToken ct = default);

    /// <summary>Writes (or replaces) the detail of a grant. Called only from the owner-approved grant route.</summary>
    Task SaveAsync(Guid grantId, WagGrantDetail detail, CancellationToken ct = default);
}

/// <summary>The default store of a host with no database: every call throws <see cref="PartUnavailableException"/>, so a lease is refused.</summary>
public sealed class UnavailableWagGrantStore : IWagGrantStore
{
    private static readonly DegradedPart _part = new("credential-broker-wag", "grant-store", ["IWagGrantStore (a database provider)"]);

    /// <inheritdoc />
    public Task<WagGrantDetail?> GetAsync(string agentId, string service, CancellationToken ct = default) =>
        Task.FromException<WagGrantDetail?>(new PartUnavailableException(_part));

    /// <inheritdoc />
    public Task SaveAsync(Guid grantId, WagGrantDetail detail, CancellationToken ct = default) =>
        Task.FromException(new PartUnavailableException(_part));
}

/// <summary>An in-memory store for tests. A grant is bound to an agent and service with <see cref="Bind"/>; <see cref="Revoke"/> drops the binding.</summary>
public sealed class InMemoryWagGrantStore : IWagGrantStore
{
    private readonly Lock _gate = new();
    private readonly Dictionary<Guid, WagGrantDetail> _details = [];
    private readonly Dictionary<(string Agent, string Service), Guid> _active = [];

    /// <summary>Marks a grant id as the active grant of an agent for a service.</summary>
    public void Bind(Guid grantId, string agentId, string service)
    {
        lock (_gate)
        {
            _active[(agentId, service)] = grantId;
        }
    }

    /// <summary>Retires the active grant of an agent for a service.</summary>
    public void Revoke(string agentId, string service)
    {
        lock (_gate)
        {
            _active.Remove((agentId, service));
        }
    }

    /// <inheritdoc />
    public Task<WagGrantDetail?> GetAsync(string agentId, string service, CancellationToken ct = default)
    {
        lock (_gate)
        {
            return Task.FromResult(_active.TryGetValue((agentId, service), out var id) && _details.TryGetValue(id, out var d) ? d : null);
        }
    }

    /// <inheritdoc />
    public Task SaveAsync(Guid grantId, WagGrantDetail detail, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(detail);
        lock (_gate)
        {
            _details[grantId] = detail;
        }

        return Task.CompletedTask;
    }
}
