using System.Collections.Concurrent;
using System.Text.Json;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Projects;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Setup.FirstRun;
using Bazaar.Server.TalentPool;
using Cdax.Setup;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Setup.Team;

/// <summary>
/// Setup step <c>team.roster</c> (doc 45 section 1.15a, PROPOSED). The owner adds the starting roster directly, with no Council vote
/// (owner, 2026-12-10): each role is submitted to the Talent Pool and hired through <see cref="ITalentPool.HireByOwnerAsync"/>. A hire never
/// grants a tool by itself, and applying a plan is not the owner's approval of one (owner, 2026-12-10): with <c>team.intake</c> on, the Architect
/// asks for <c>kanban.create_task</c>, the step releases it (so it shows in the pending list) and the hire waits for the owner's device-signed
/// approval (doc 32 5a); applying again hires it. The step also wires <c>Bazaar:Intake:ProjectId</c> and <c>VaultId</c> (doc 12). A second apply is a reconcile: roles already hired are skipped
/// (recorded in <see cref="TeamRosterState"/>).
/// </summary>
public sealed class TeamSetupStep(
    ITalentPool pool,
    IFirstRunOwner owner,
    IDefaultAgentRoutes routes,
    TeamRosterState state,
    ITalentToolGrantApproval? approvals,
    IProjectStore? projects,
    Func<string> dataRoot,
    Func<string, string?> config,
    IAuditLog? audit,
    TimeProvider? clock = null,
    Microsoft.Extensions.Logging.ILogger? log = null,
    IAgentRoleWriter? roles = null) : ISetupStep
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

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, (byte[]? Previous, bool Changed)> _intakeByPlanHash = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Id => StepId;

    /// <inheritdoc />
    public int Order => StepOrder;

    /// <inheritdoc />
    public async Task<SetupStepResult> ApplyAsync(SetupPlan plan, SetupApplyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(context);

        if (!TeamSetupSettings.All.Any(d => plan.Settings.ContainsKey(d.Name)))
        {
            return new SetupStepResult(true, "No team settings in the plan; no roster is hired.");
        }

        foreach (var definition in TeamSetupSettings.All)
        {
            if (plan.Settings.TryGetValue(definition.Name, out var element) && definition.CheckValue(element) is { } invalid)
            {
                return new SetupStepResult(false, $"{definition.Name} {invalid}");
            }
        }

        var slug = plan.Settings.TryGetValue(TeamSetupSettings.TemplateName, out var t) ? t.GetString() ?? TeamRosterTemplates.None : TeamRosterTemplates.None;
        var intake = plan.Settings.TryGetValue(TeamSetupSettings.IntakeName, out var i) && i.GetBoolean();
        var workLoop = plan.Settings.TryGetValue(TeamSetupSettings.WorkLoopName, out var w) && w.GetBoolean();
        var entries = TeamRosterTemplates.Entries(slug);
        if (entries.Count == 0)
        {
            return new SetupStepResult(true, "Team template is none; no roster is hired.");
        }

        if (await owner.GetOwnerPrincipalIdAsync(cancellationToken).ConfigureAwait(false) is not { } ownerId)
        {
            return new SetupStepResult(false, "No owner exists yet. The owner step must run before the team step.");
        }

        var models = await routes.GetWhitelistAsync([], Profile, cancellationToken).ConfigureAwait(false);
        if (models.Count == 0)
        {
            // A step result is not written anywhere an operator reads, and this one is a success; the log is where a fresh install shows why nobody was hired.
            if (log is not null)
            {
                TeamSetupLog.NoClaudeSource(log);
            }

            return new SetupStepResult(true, "No Claude model source is available, so no roster is hired yet. Apply again once the gateway has one.");
        }

        if (intake || workLoop)
        {
            if (approvals is null || projects is null)
            {
                return new SetupStepResult(false, "team.intake and team.work_loop need the Talent Pool grant approval store and the Projects module, and one is not installed. Nothing was hired.");
            }

            Guid? vaultId = null;
            if (intake)
            {
                if (!Guid.TryParse(config(TeamSetupContract.VaultIdConfigKey), out var parsed))
                {
                    return new SetupStepResult(false, $"team.intake needs {TeamSetupContract.VaultIdConfigKey} (the Vault the Constitution step uses; setup's default Vault from config/vault.json counts). Nothing was hired.");
                }

                vaultId = parsed;
            }

            if (await EnsureProjectAsync(projects, cancellationToken).ConfigureAwait(false) is not { } projectId)
            {
                return new SetupStepResult(false, "The company project could not be made. Nothing was hired.");
            }

            try
            {
                _intakeByPlanHash.TryAdd(context.PlanHash, IntakeHostConfig.Write(dataRoot(), IntakeHostConfig.Render(projectId, vaultId, ryusei: workLoop, planningParticipants: intake && workLoop ? [.. entries.Select(e => e.Name).Where(n => !string.Equals(n, TeamRosterTemplates.PlannerRole, StringComparison.OrdinalIgnoreCase))] : null)));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new SetupStepResult(false, "The intake host configuration file could not be written. Nothing was hired.");
            }
        }
        else
        {
            // Roster hires may ask for tools, and the owner signs those grants from a device (doc 45 section 1.15a, "Tool grant routes"): the optional grant routes are on with the team.
            try
            {
                _intakeByPlanHash.TryAdd(context.PlanHash, IntakeHostConfig.Write(dataRoot(), IntakeHostConfig.RenderGrantRoutesOnly()));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new SetupStepResult(false, "The grant routes host configuration file could not be written. Nothing was hired.");
            }
        }

        var owned = ownerId.ToString("D");
        int submitted = 0, newlyHired = 0, total = 0, refused = 0, waiting = 0;
        foreach (var entry in entries)
        {
            var manifest = new SoulManifest(entry.Name, entry.Prompt, entry.Tools(intake, workLoop), models, []);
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

            // Held with the grant listener's lock: whichever of the two sees an unhired key first hires it, the other finds it hired.
            await TeamRosterState.HireLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (state.Load().Contains(hireKey))
                {
                    total++;
                    continue;
                }

                // A tool needs the owner's device-signed approval; setup never records one. The hire call still releases the template
                // (so it shows in the pending list) and then refuses to create the agent until the approval exists.
                var needsSignature = manifest.ToolAllowlist.Count > 0
                    && (approvals is null || !await approvals.IsApprovedAsync(hireKey, manifest.ToolAllowlist, cancellationToken).ConfigureAwait(false));
                try
                {
                    var agentId = await pool.HireByOwnerAsync(submit.TemplateId, submit.Version, owned, cancellationToken).ConfigureAwait(false);
                    state.Add(hireKey);

                    // The hire leaves agent.role empty, and dispatch and the planning round find agents by role name.
                    await RosterRoleStamp.TryStampAsync(roles, agentId, entry.Name, cancellationToken).ConfigureAwait(false);
                    newlyHired++;
                    total++;
                }
                catch (InstantiationRefusedException)
                {
                    if (needsSignature)
                    {
                        state.AddPending(hireKey);
                        waiting++;
                    }
                    else
                    {
                        refused++;
                    }
                }
            }
            finally
            {
                TeamRosterState.HireLock.Release();
            }
        }

        if (audit is not null)
        {
            try
            {
                await audit.AppendAsync(new AuditEntry(_clock.GetUtcNow(), _actor, AuditKind, AuditPayload(slug, intake, workLoop, submitted, newlyHired, total, refused, waiting, context.PlanHash), context.OperatorIdentity), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Hires already made are not undone (an agent leaves through its own lifecycle, doc 07); the failure is reported.
                return new SetupStepResult(false, "The audit log refused the team entry. Agents already hired stay hired; apply again to record it.");
            }
        }

        return new SetupStepResult(true, $"Team roster {slug}: {entries.Count} roles, {submitted} newly submitted, {newlyHired} hired now, {total} hired in total, {refused} refused{(intake ? ", intake wired" : string.Empty)}{(workLoop ? ", work-loop tools asked for" : string.Empty)}{(waiting > 0 ? $". {waiting} waiting for your device signature on the tool grant; apply again after approving" : string.Empty)}.");
    }

    /// <inheritdoc />
    public Task RollbackAsync(SetupPlan plan, SetupApplyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_intakeByPlanHash.TryRemove(context.PlanHash, out var written) && written.Changed)
        {
            IntakeHostConfig.Restore(dataRoot(), written.Previous);
        }

        return Task.CompletedTask;
    }

    private static async Task<Guid?> EnsureProjectAsync(IProjectStore projects, CancellationToken ct)
    {
        var existing = await projects.GetAsync(TeamSetupContract.IntakeProjectSlug, ct).ConfigureAwait(false);
        if (existing is null)
        {
            var made = await projects.CreateAsync(ProjectActor.Owner(), TeamSetupContract.IntakeProjectSlug, "Company", ct).ConfigureAwait(false);
            if (!made.Succeeded && made.Error != ProjectError.SlugTaken)
            {
                return null;
            }

            existing = await projects.GetAsync(TeamSetupContract.IntakeProjectSlug, ct).ConfigureAwait(false);
        }

        return existing?.State == ProjectState.Active ? existing.Id : null;
    }

    private static string AuditPayload(string slug, bool intake, bool workLoop, int submitted, int hiredNow, int total, int refused, int waiting, string planHash)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("step", StepId);
            w.WriteString("template", slug);
            w.WriteBoolean("intake", intake);
            w.WriteBoolean("workLoop", workLoop);
            w.WriteNumber("submitted", submitted);
            w.WriteNumber("hiredNow", hiredNow);
            w.WriteNumber("hiredTotal", total);
            w.WriteNumber("refused", refused);
            w.WriteNumber("waitingForSignature", waiting);
            w.WriteString("planHash", planHash);
            w.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }
}
