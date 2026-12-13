using System.Collections.Concurrent;
using Bazaar.Server.CodingGit;

namespace Bazaar.Server.CodingRunner;

/// <summary>An agent's stored model policy, as far as the coding harness needs it.</summary>
/// <param name="DefaultRoute">The route or model used when a request names none, or null.</param>
/// <param name="Entries">The provider-qualified models and routes the agent may use, in the order written.</param>
public sealed record AgentModelPolicyFacts(string? DefaultRoute, IReadOnlyList<string> Entries);

/// <summary>Reads an agent's stored model policy. The host binds it over the gateway's per-agent policy (doc 05); null means the agent has none.</summary>
public interface IAgentModelPolicyLookup
{
    /// <summary>Returns the agent's policy, or null.</summary>
    Task<AgentModelPolicyFacts?> GetAsync(string agentId, CancellationToken cancellationToken);
}

/// <summary>
/// The model record of an agent that has no <c>Coding:Harness:Models:&lt;agentId&gt;</c> entry (doc 17, "Model record of a hired agent").
/// A hire writes the agent's model policy from the company default route (doc 05); this derives the record from it: the model is the policy's
/// default route (else its first entry), the credited name is that model, the whitelist is the policy's entries, and the credit email is the
/// operator's <c>Coding:Harness:ModelCreditEmail</c>. A configured entry wins. No policy, or an unusable name, gives no record, so a commit or
/// review still fails closed. Results are cached for a short time so a changed policy is seen without a restart.
/// </summary>
public sealed class PolicyBackedCodingAgentModels : ICodingAgentModels
{
    /// <summary>Configuration key of the credit email used for derived records.</summary>
    public const string CreditEmailKey = "Coding:Harness:ModelCreditEmail";

    private static readonly TimeSpan _ttl = TimeSpan.FromSeconds(30);

    private readonly ICodingAgentModels _configured;
    private readonly IAgentModelPolicyLookup _lookup;
    private readonly string _email;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, (DateTimeOffset At, CodingAgentModel? Model)> _cache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Creates the source over the configured one, the policy lookup and the credit email.</summary>
    public PolicyBackedCodingAgentModels(ICodingAgentModels configured, IAgentModelPolicyLookup lookup, string creditEmail, TimeProvider time)
    {
        ArgumentNullException.ThrowIfNull(configured);
        ArgumentNullException.ThrowIfNull(lookup);
        ArgumentException.ThrowIfNullOrWhiteSpace(creditEmail);
        ArgumentNullException.ThrowIfNull(time);
        _configured = configured;
        _lookup = lookup;
        _email = creditEmail;
        _time = time;
    }

    /// <inheritdoc />
    public CodingAgentModel? Find(string agentId)
    {
        var fixedModel = _configured.Find(agentId);
        if (fixedModel is not null)
        {
            return fixedModel;
        }

        var now = _time.GetUtcNow();
        if (_cache.TryGetValue(agentId, out var hit) && now - hit.At < _ttl)
        {
            return hit.Model;
        }

        // The tool handlers are synchronous at this seam; the read is one indexed row and the result is cached.
        var facts = Task.Run(() => _lookup.GetAsync(agentId, CancellationToken.None)).GetAwaiter().GetResult();
        var model = Derive(facts);
        _cache[agentId] = (now, model);
        return model;
    }

    /// <inheritdoc />
    public IReadOnlyCollection<CodingAgentModel> All() =>
        [.. _configured.All(), .. _cache.Values.Select(v => v.Model).OfType<CodingAgentModel>()];

    private CodingAgentModel? Derive(AgentModelPolicyFacts? facts)
    {
        if (facts is null || facts.Entries.Count == 0)
        {
            return null;
        }

        var modelId = (facts.DefaultRoute ?? facts.Entries[0]).Trim();
        if (modelId.Length == 0 || !GitIdentityText.IsSafeName(modelId))
        {
            return null;
        }

        return new CodingAgentModel(modelId, modelId, _email, facts.Entries.ToHashSet(StringComparer.Ordinal));
    }
}
