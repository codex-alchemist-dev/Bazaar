using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using Bazaar.Contracts.Memory;
using Bazaar.Server.Constellation.Memory.Retrieval;
using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Constellation.Memory.Trust;
using Bazaar.Server.PrivacyAudit;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Vault.Access;

namespace Bazaar.Server.Constellation.Memory.Context;

/// <summary>
/// Who asks for memory context. The identity comes from the session, never from the request body (docs/design/constellation-memory-graph.md,
/// "Retrieval operation", Authorisation). Use the factories.
/// </summary>
/// <param name="Kind">Agent or Owner. Any other kind is refused.</param>
/// <param name="AgentId">The session's agent id for an agent caller; null for the owner.</param>
/// <param name="Actor">The audit actor, for example <c>agent:ada</c> or <c>owner:&lt;principal id&gt;</c>. Also the rate-limit key.</param>
/// <param name="Session">The session or connection id, for the audit entry; null when there is none.</param>
/// <param name="Route">How the call arrived: <c>memory.context</c> for the wire command, <c>in_process</c> for the agent runtime.</param>
public sealed record MemoryContextCaller(VaultPrincipalKind Kind, string? AgentId, string Actor, string? Session, string Route)
{
    /// <summary>The in-process route name.</summary>
    public const string InProcessRoute = "in_process";

    /// <summary>An agent's own session.</summary>
    public static MemoryContextCaller Agent(string agentId, string? session = null, string route = InProcessRoute)
    {
        if (!VaultPath.IsValidIdentifier(agentId))
        {
            throw new ArgumentException("The agent id must be a single valid path segment.", nameof(agentId));
        }

        return new MemoryContextCaller(VaultPrincipalKind.Agent, agentId, "agent:" + agentId, session, route);
    }

    /// <summary>The owner, with the audit actor of the owner principal.</summary>
    public static MemoryContextCaller Owner(string actor, string? session = null, string route = InProcessRoute)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);
        return new MemoryContextCaller(VaultPrincipalKind.Owner, null, actor, session, route);
    }
}

/// <summary>The outcome of a memory context call: the result, or a <see cref="MemoryContextErrorCodes"/> code with a message that quotes no content.</summary>
public sealed record MemoryContextOutcome(MemoryContextResult? Result, string? ErrorCode, string? Message)
{
    /// <summary>True when <see cref="Result"/> is set.</summary>
    public bool IsSuccess => Result is not null;

    public static MemoryContextOutcome Ok(MemoryContextResult result) => new(result ?? throw new ArgumentNullException(nameof(result)), null, null);

    public static MemoryContextOutcome Fail(string code, string message) => new(null, code, message);
}

/// <summary>Tuning of the retrieval operation that is not an operator setting. Defaults are the shipped values.</summary>
/// <param name="MaxHops">Graph expansion depth (default 1; the retriever caps it at 2).</param>
/// <param name="TopK">Fused seeds kept before expansion.</param>
/// <param name="SeedCandidates">Blocks taken from each of the lexical and vector queries before collapsing to docs.</param>
/// <param name="ExcerptChars">The longest excerpt per hit, in characters, before T1 quoting.</param>
/// <param name="MaxAlreadyInContext">The most ids accepted in <c>AlreadyInContext</c>.</param>
public sealed record MemoryContextOptions(int MaxHops = 1, int TopK = 20, int SeedCandidates = 50, int ExcerptChars = 1600, int MaxAlreadyInContext = 500);

/// <summary>The retrieval operation a model turn uses to ask for packed memory context.</summary>
public interface IMemoryContextService
{
    /// <summary>Retrieves, packs and audits. Never throws for an embedding failure; refusals come back as an outcome code.</summary>
    Task<MemoryContextOutcome> RetrieveAsync(MemoryContextCaller caller, MemoryContextRequest request, CancellationToken ct);
}
