using Bazaar.Server.Agents;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Inbox;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.TeamChat;

namespace Bazaar.Server.WorkLife.Cover;

/// <summary>The production <see cref="ICoverWorld"/> over the agent ports, the work-life reader and cover resolver, and the visible pinger.</summary>
public sealed class CoverWorld(
    IAgentStore agents,
    IInboxStore inbox,
    IGcPinger pinger,
    ICoverResolver resolver,
    CoverOptions options,
    IAgentAvailabilityReader? availability = null,
    IEnumerable<IAsyncAgentWakeGate>? gates = null) : ICoverWorld
{
    /// <summary>The reason text for a retired agent.</summary>
    public const string Retired = "retired";

    /// <summary>The reason text for an agent on vacation.</summary>
    public const string OnVacation = "on vacation";

    /// <summary>The reason text for an agent whose token quota is used up.</summary>
    public const string OverQuota = "over its token quota";

    private readonly IReadOnlyList<IAsyncAgentWakeGate> _gates = [.. gates ?? []];

    /// <inheritdoc />
    public async Task<IReadOnlyList<CoverItem>> ListWaitingMentionsAsync(int limit, CancellationToken ct)
    {
        var result = new List<CoverItem>();
        foreach (var agentId in await agents.ListIdsAsync(ct).ConfigureAwait(false))
        {
            var mentions = (await inbox.PeekDueAsync(agentId, 25, ct).ConfigureAwait(false))
                .Where(r => r.Kind == InboxKind.Mention && r.GcId is not null && r.GcSeq is not null).ToList();
            if (mentions.Count == 0 || await ReasonAsync(agentId, ct).ConfigureAwait(false) is not { } reason)
            {
                continue;
            }

            var name = (await agents.GetListingAsync(agentId, ct).ConfigureAwait(false))?.Name ?? agentId.ToString("D");
            result.AddRange(mentions.Select(m => new CoverItem(m.InboxItemId, agentId, name, m.GcId!.Value, m.GcSeq!.Value, reason)));
        }

        return [.. result.Take(limit)];
    }

    /// <summary>Why the agent cannot answer for cover purposes, or null when it can (or is only off shift, on a break, draining or capacity-blocked).</summary>
    public async Task<string?> ReasonAsync(Guid agentId, CancellationToken ct)
    {
        if (await agents.GetAsync(agentId, ct).ConfigureAwait(false) is not { } record)
        {
            return null;
        }

        if (record.State == AgentState.Retired)
        {
            return Retired;
        }

        if (availability is not null)
        {
            var now = availability is IAgentOwnAvailability own
                ? await own.GetOwnAsync(agentId, ct).ConfigureAwait(false)
                : await availability.GetAsync(agentId, ct).ConfigureAwait(false);
            if (!now.CanWake && string.Equals(now.Reason, OnVacation, StringComparison.Ordinal))
            {
                return OnVacation;
            }
        }

        foreach (var gate in _gates)
        {
            var decision = await gate.CheckAsync(agentId, ct).ConfigureAwait(false);
            if (!decision.Allowed && decision.Reason?.Contains("token quota", StringComparison.OrdinalIgnoreCase) == true)
            {
                return OverQuota;
            }
        }

        return null;
    }

    /// <inheritdoc />
    public async Task<Guid?> ResolveCoverAsync(Guid agentId, CancellationToken ct) => await resolver.ResolveCoverAsync(agentId, ct).ConfigureAwait(false);

    /// <inheritdoc />
    public async Task<(string Name, bool IsMember)> CoverInGcAsync(Guid coverId, Guid gcId, CancellationToken ct)
    {
        var name = (await agents.GetListingAsync(coverId, ct).ConfigureAwait(false))?.Name ?? coverId.ToString("D");
        var roster = await pinger.MembersAsync(gcId, ct).ConfigureAwait(false);
        return (name, roster.ActiveMembers.Any(m => m.PrincipalId == coverId && !string.IsNullOrEmpty(m.Handle)));
    }

    /// <inheritdoc />
    public async Task<bool> PostHandOverAsync(CoverItem item, Guid coverId, string coverName, string key, CancellationToken ct) =>
        (await pinger.PostAsync(item.GcId, coverId, key, CoverText.HandOver(item, coverId, coverName), ct).ConfigureAwait(false)).Posted;

    /// <inheritdoc />
    public async Task<bool> PostNoticeAsync(CoverItem item, string key, CancellationToken ct) =>
        (await pinger.PostAsync(item.GcId, item.AgentId, key, CoverText.NoCover(item), ct).ConfigureAwait(false)).Posted;

    /// <inheritdoc />
    public async Task<bool> CompleteAsync(CoverItem item, CancellationToken ct)
    {
        var claimed = await inbox.ClaimByIdAsync(item.AgentId, options.Holder, [item.ItemId], ct).ConfigureAwait(false);
        return claimed.Count > 0 && await inbox.CompleteAsync(options.Holder, claimed, ct).ConfigureAwait(false) > 0;
    }
}
