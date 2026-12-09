namespace Bazaar.Server.OriginSets;

/// <summary>Settings of the write-set audit gate (doc 59 section 5). Tighten only: nothing here can waive the audit or the egress check.</summary>
/// <param name="MinAuditors">How many distinct qualifying agents must approve (at least 1; the shipped default is 2, as for peer approval of accounts). An owner approval alone is enough.</param>
/// <param name="MaxAuditAge">An audit older than this does not count.</param>
public sealed record WriteAuditOptions(int MinAuditors = 2, TimeSpan? MaxAuditAge = null)
{
    /// <summary>The age limit with its default of seven days.</summary>
    public TimeSpan EffectiveMaxAge => MaxAuditAge is { } a && a > TimeSpan.Zero ? a : TimeSpan.FromDays(7);

    /// <summary>The quorum, never below one.</summary>
    public int EffectiveMinAuditors => Math.Max(1, MinAuditors);
}

/// <summary>
/// The only way a site joins a session's write set (doc 59 sections 5 and 7, owner 2026-12-09 on the site-allowlist question). It needs: the
/// requester known; the domain already on the requester's egress allowlist; no qualifying refusal; and an owner approval, or enough
/// approvals from distinct agents whose tier is higher than the requester's, whose session was untainted, and whose audit is recent. A vote
/// result adds nothing by itself, and a lower-tier or equal-tier agent's say-so never counts.
/// </summary>
public sealed class AuditedWriteSetFeed(
    IOriginSetStore store,
    IRegistrableDomainResolver domains,
    ISiteWriteAuditSource? audits,
    IAgentTierSource? tiers,
    IEgressAllowlistCheck? egress,
    WriteAuditOptions options,
    TimeProvider time) : IWriteSetFeed
{
    /// <inheritdoc />
    public async ValueTask<WriteSetResult> TryAddAsync(WriteSetRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var domain = domains.Resolve(request.Host);
        if (store.GetSets(request.SessionKey).Write.Contains(domain))
        {
            return new WriteSetResult(true, "already_in_write_set");
        }

        if (audits is null || tiers is null || egress is null)
        {
            return new WriteSetResult(false, "audit_unavailable");
        }

        try
        {
            if (await tiers.GetTierAsync(request.AgentId, cancellationToken).ConfigureAwait(false) is not { } requesterTier)
            {
                return new WriteSetResult(false, "unknown_requester");
            }

            if (!await egress.AllowsAsync(request.AgentId, domain, cancellationToken).ConfigureAwait(false))
            {
                return new WriteSetResult(false, "egress_not_allowed");
            }

            var cutoff = time.GetUtcNow() - options.EffectiveMaxAge;
            var approvers = new HashSet<string>(StringComparer.Ordinal);
            var ownerApproved = false;
            foreach (var audit in await audits.GetAsync(domain, cancellationToken).ConfigureAwait(false))
            {
                if (!string.Equals(domains.Resolve(audit.Domain), domain, StringComparison.Ordinal) || audit.At < cutoff)
                {
                    continue;
                }

                if (audit.ByOwner)
                {
                    if (!audit.Approved)
                    {
                        return new WriteSetResult(false, "vetoed");
                    }

                    ownerApproved = true;
                    continue;
                }

                if (audit.AuditorAgentId is not { Length: > 0 } auditor
                    || string.Equals(auditor, request.AgentId, StringComparison.Ordinal)
                    || !audit.AuditorSessionUntainted
                    || await tiers.GetTierAsync(auditor, cancellationToken).ConfigureAwait(false) is not { } auditorTier
                    || auditorTier <= requesterTier)
                {
                    continue;
                }

                if (!audit.Approved)
                {
                    return new WriteSetResult(false, "vetoed");
                }

                approvers.Add(auditor);
            }

            if (!ownerApproved && approvers.Count < options.EffectiveMinAuditors)
            {
                return new WriteSetResult(false, "not_enough_audits");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return new WriteSetResult(false, "audit_unavailable");
        }

        store.AddWrite(request.SessionKey, domain);
        return new WriteSetResult(true, "added");
    }
}
