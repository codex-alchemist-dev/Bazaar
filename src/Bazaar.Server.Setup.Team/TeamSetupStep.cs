using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Setup.FirstRun;
using Bazaar.Server.TalentPool;
using Cdax.Setup;

namespace Bazaar.Server.Setup.Team;

/// <summary>
/// Setup step <c>team.roster</c> (doc 45 section 1.15a, PROPOSED): submits the roster template's manifests to the Talent Pool, opens a
/// Council hire vote for each in the general GC, and instantiates those whose vote passed. It never creates an agent outside the hiring gate
/// and never asks for a tool grant. A second apply is a reconcile: released entries are hired once (recorded in <see cref="TeamRosterState"/>),
/// pending ones stay pending, blocked ones are reported and not proposed again.
/// </summary>
public sealed class TeamSetupStep(
    ITalentPool pool,
    IFirstRunOwner owner,
    IGeneralGcReader generalGc,
    IDefaultAgentRoutes routes,
    TeamRosterState state,
    IAuditLog? audit,
    TimeProvider? clock = null) : ISetupStep
{
    /// <summary>The step id.</summary>
    public const string StepId = TeamSetupContract.StepId;

    /// <summary>The audit kind of this step's entry.</summary>
    public const string AuditKind = "setup.team.reconciled";

    /// <summary>After the first-run seed (135) and the install settings (1500).</summary>
    public const int StepOrder = 1540;

    /// <summary>The routing profile used to list the models a roster agent may use.</summary>
    public const string Profile = "balanced";

    private const string _actor = "setup:team";
    private static readonly TimeSpan _voteWindow = TimeSpan.FromDays(7);

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;

    /// <inheritdoc />
    public string Id => StepId;

    /// <inheritdoc />
    public int Order => StepOrder;

    /// <inheritdoc />
    public async Task<SetupStepResult> ApplyAsync(SetupPlan plan, SetupApplyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(context);

        if (!plan.Settings.TryGetValue(TeamSetupSettings.TemplateName, out var element))
        {
            return new SetupStepResult(true, "No team template in the plan; no roster is hired.");
        }

        if (TeamSetupSettings.Template.CheckValue(element) is { } invalid)
        {
            return new SetupStepResult(false, $"{TeamSetupSettings.TemplateName} {invalid}");
        }

        var slug = element.GetString() ?? TeamRosterTemplates.None;
        var entries = TeamRosterTemplates.Entries(slug);
        if (entries.Count == 0)
        {
            return new SetupStepResult(true, "Team template is none; no roster is hired.");
        }

        if (await owner.GetOwnerPrincipalIdAsync(cancellationToken).ConfigureAwait(false) is not { } ownerId)
        {
            return new SetupStepResult(false, "No owner exists yet. The owner step must run before the team step.");
        }

        if (await generalGc.GetGeneralGcIdAsync(cancellationToken).ConfigureAwait(false) is not { } gcId)
        {
            return new SetupStepResult(false, "There is no general group chat to hold the hire votes. Enable firstRun.seedGeneralGc first.");
        }

        var models = await routes.GetWhitelistAsync([], Profile, cancellationToken).ConfigureAwait(false);
        if (models.Count == 0)
        {
            return new SetupStepResult(true, "No Claude model source is available, so no roster is hired yet. Apply again once the gateway has one.");
        }

        var hired = state.Load();
        int submitted = 0, pending = 0, released = 0, newlyHired = 0, blocked = 0, refused = 0;
        foreach (var entry in entries)
        {
            var manifest = new SoulManifest(entry.Name, entry.Prompt, [], models, []);
            TemplateSubmitResult submit;
            try
            {
                submit = await pool.SubmitAsync(manifest, _actor, cancellationToken).ConfigureAwait(false);
            }
            catch (ManifestRejectedException)
            {
                refused++;
                continue;
            }

            if (!submit.IsDuplicate)
            {
                submitted++;
            }

            var hireKey = $"{submit.TemplateId}@{submit.Version}";
            if (hired.Contains(hireKey))
            {
                released++;
                continue;
            }

            var view = await pool.GetAsync(submit.TemplateId, submit.Version, cancellationToken).ConfigureAwait(false);
            var standing = view?.Standing ?? TemplateStanding.Quarantined;
            if (standing == TemplateStanding.Quarantined)
            {
                standing = await pool.ProposeHireAsync(submit.TemplateId, submit.Version, gcId, ownerId.ToString("D"), _clock.GetUtcNow() + _voteWindow, cancellationToken).ConfigureAwait(false);
            }

            switch (standing)
            {
                case TemplateStanding.Released:
                    try
                    {
                        await pool.InstantiateAsync(submit.TemplateId, submit.Version, _actor, cancellationToken).ConfigureAwait(false);
                        state.Add(hireKey);
                        newlyHired++;
                        released++;
                    }
                    catch (InstantiationRefusedException)
                    {
                        refused++;
                    }

                    break;
                case TemplateStanding.Blocked:
                    blocked++;
                    break;
                default:
                    pending++;
                    break;
            }
        }

        if (audit is not null)
        {
            try
            {
                await audit.AppendAsync(new AuditEntry(_clock.GetUtcNow(), _actor, AuditKind, AuditPayload(slug, submitted, pending, released, newlyHired, blocked, refused, context.PlanHash), context.OperatorIdentity), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Hires already made are not undone (an agent leaves through its own lifecycle, doc 07); the failure is reported.
                return new SetupStepResult(false, "The audit log refused the team entry. Agents already hired stay hired; apply again to record it.");
            }
        }

        return new SetupStepResult(true, $"Team roster {slug}: {entries.Count} roles, {submitted} newly submitted, {pending} waiting for their Council vote, {newlyHired} hired now, {released} hired in total, {blocked} blocked, {refused} refused.");
    }

    /// <inheritdoc />
    public Task RollbackAsync(SetupPlan plan, SetupApplyContext context, CancellationToken cancellationToken) => Task.CompletedTask;

    private static string AuditPayload(string slug, int submitted, int pending, int released, int hired, int blocked, int refused, string planHash)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("step", StepId);
            w.WriteString("template", slug);
            w.WriteNumber("submitted", submitted);
            w.WriteNumber("pending", pending);
            w.WriteNumber("released", released);
            w.WriteNumber("hiredNow", hired);
            w.WriteNumber("blocked", blocked);
            w.WriteNumber("refused", refused);
            w.WriteString("planHash", planHash);
            w.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }
}
