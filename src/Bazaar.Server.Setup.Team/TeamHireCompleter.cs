using System.Text.Json;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.TalentPool;

namespace Bazaar.Server.Setup.Team;

/// <summary>
/// Completes a roster hire that waited for the owner's device-signed tool grant (doc 45 1.15a, PROPOSED). The Talent Pool's grant approver
/// calls it after it recorded the owner's signed grant. It acts only on hire keys this module parked (<see cref="TeamRosterState.LoadPending"/>),
/// hires as the signing owner, and is idempotent: under <see cref="TeamRosterState.HireLock"/> a key already hired, or never parked, is a no-op.
/// </summary>
public sealed class TeamHireCompleter(ITalentPool? pool, TeamRosterState state, IAuditLog? audit, TimeProvider? clock = null, IAgentRoleWriter? roles = null) : IToolGrantApprovalListener
{
    /// <summary>The audit kind of the completion entry.</summary>
    public const string AuditKind = "setup.team.completed";

    private const string _actor = "setup:team";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <inheritdoc />
    public async Task OnApprovedAsync(string templateId, int version, string approvedBy, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(templateId);
        ArgumentException.ThrowIfNullOrWhiteSpace(approvedBy);
        if (pool is null)
        {
            return;
        }

        var hireKey = $"{templateId}@{version}";
        await TeamRosterState.HireLock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (!state.LoadPending().Contains(hireKey) || state.Load().Contains(hireKey))
            {
                return;
            }

            string agentId;
            try
            {
                agentId = await pool.HireByOwnerAsync(templateId, version, approvedBy, ct).ConfigureAwait(false);
            }
            catch (InstantiationRefusedException)
            {
                // Still not hireable (for example a model left the whitelist): it stays parked and the next apply reports it.
                return;
            }

            state.Add(hireKey);

            // A parked key is a roster hire, and the template name is the roster role name; the hire leaves agent.role empty.
            if (roles is not null && await pool.GetAsync(templateId, version, ct).ConfigureAwait(false) is { } view)
            {
                await RosterRoleStamp.TryStampAsync(roles, agentId, view.Template.Manifest.Name, ct).ConfigureAwait(false);
            }
        }
        finally
        {
            TeamRosterState.HireLock.Release();
        }

        if (audit is not null)
        {
            using var stream = new MemoryStream();
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteString("step", TeamSetupContract.StepId);
                w.WriteNumber("completed", 1);
                w.WriteEndObject();
            }

            await audit.AppendAsync(new AuditEntry(_clock.GetUtcNow(), _actor, AuditKind, System.Text.Encoding.UTF8.GetString(stream.ToArray()), approvedBy), ct).ConfigureAwait(false);
        }
    }
}
