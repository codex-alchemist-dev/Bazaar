using Bazaar.Contracts.Gateway;

namespace Bazaar.Server.Gateway.Data;

/// <summary>Which kind of model a call needs. Chat routes use only <c>chat</c> models, embedding routes only <c>embedding</c> models.</summary>
public enum GwModelKind
{
    Chat,
    Embedding,
}

/// <summary>A row of <c>gw_quota_state</c>: one provider key and model class, never one agent.</summary>
public sealed record GwQuotaState(
    string ProviderId,
    string KeyRef,
    string ModelClass,
    QuotaState State,
    DateTimeOffset? Until,
    string ObservedJson);

/// <summary>The stored form of an agent policy (<c>agent_model_policy</c>), with who changed it and when.</summary>
public sealed record AgentModelPolicyRow(
    string AgentId,
    IReadOnlyList<string> Allowed,
    string? DefaultRoute,
    long Version,
    string ChangedBy,
    DateTimeOffset ChangedAt);
