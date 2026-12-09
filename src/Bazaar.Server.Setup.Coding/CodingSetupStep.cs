using System.Collections.Concurrent;
using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Cdax.Setup;

namespace Bazaar.Server.Setup.Coding;

/// <summary>
/// Setup step <c>coding.harness</c> (doc 45 section 1.15a, PROPOSED): projects the audited <c>coding.*</c> install settings into
/// <c>config/coding.json</c>, so the doc 17 harness registers at the next host start. It never claims the harness is active: active needs every
/// harness port bound, which the host's <c>coding-harness</c> health row reports. A change is audited; if the audit refuses, the file is put back.
/// </summary>
public sealed class CodingSetupStep(Func<string> dataRoot, IAuditLog? audit, TimeProvider? clock = null) : ISetupStep
{
    /// <summary>The step id.</summary>
    public const string StepId = CodingSetupContract.StepId;

    /// <summary>The audit kind of this step's entry.</summary>
    public const string AuditKind = "setup.coding.configured";

    /// <summary>After the install settings (1500) and the WAG step (1520).</summary>
    public const int StepOrder = 1530;

    private const string _actor = "setup";

    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly ConcurrentDictionary<string, (byte[]? Previous, bool Changed)> _previousByPlanHash = new(StringComparer.Ordinal);

    /// <inheritdoc />
    public string Id => StepId;

    /// <inheritdoc />
    public int Order => StepOrder;

    /// <inheritdoc />
    public async Task<SetupStepResult> ApplyAsync(SetupPlan plan, SetupApplyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(context);

        if (!CodingSetupSettings.All.Any(d => plan.Settings.ContainsKey(d.Name)))
        {
            return new SetupStepResult(true, "No coding settings in the plan; the harness stays as configured.");
        }

        foreach (var definition in CodingSetupSettings.All)
        {
            if (plan.Settings.TryGetValue(definition.Name, out var element) && definition.CheckValue(element) is { } invalid)
            {
                return new SetupStepResult(false, $"{definition.Name} {invalid}");
            }
        }

        var enabled = plan.Settings.TryGetValue(CodingSetupSettings.EnabledName, out var e) && e.GetBoolean();
        var repo = plan.Settings.TryGetValue(CodingSetupSettings.RepoName, out var r) ? r.GetString() ?? string.Empty : string.Empty;
        var email = plan.Settings.TryGetValue(CodingSetupSettings.NoreplyEmailName, out var m) ? m.GetString() ?? string.Empty : string.Empty;

        var checks = plan.Settings.TryGetValue(CodingSetupSettings.ChecksName, out var c) ? c.GetString() ?? CodingSetupContract.DotnetChecks : CodingSetupContract.DotnetChecks;

        if (enabled && repo.Length == 0)
        {
            return new SetupStepResult(false, "coding.repo is required when coding.enabled is true.");
        }

        if (enabled && email.Length == 0)
        {
            return new SetupStepResult(false, "coding.git_noreply_email is required when coding.enabled is true.");
        }

        if (enabled && audit is null)
        {
            return new SetupStepResult(false, "Cannot enable the coding harness: the audit log is not available. Nothing was written.");
        }

        (byte[]? Previous, bool Changed) written;
        try
        {
            written = CodingHostConfig.Write(dataRoot(), CodingHostConfig.Render(enabled, repo, email, checks));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new SetupStepResult(false, "The coding host configuration file could not be written.");
        }

        _previousByPlanHash.TryAdd(context.PlanHash, written);
        if (audit is not null && written.Changed)
        {
            try
            {
                await audit.AppendAsync(new AuditEntry(_clock.GetUtcNow(), _actor, AuditKind, AuditPayload(enabled, repo.Length > 0, email.Length > 0, checks, context.PlanHash), context.OperatorIdentity), cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                CodingHostConfig.Restore(dataRoot(), written.Previous);
                _previousByPlanHash.TryRemove(context.PlanHash, out _);
                return new SetupStepResult(false, "The audit log refused the coding entry; the configuration file was put back.");
            }
        }

        return new SetupStepResult(true, enabled
            ? "Coding harness is on from the next host start. It is active only when every harness port is bound: the admin health row coding-harness says which are not."
            : "Coding harness is off.");
    }

    /// <inheritdoc />
    public Task RollbackAsync(SetupPlan plan, SetupApplyContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_previousByPlanHash.TryRemove(context.PlanHash, out var written) && written.Changed)
        {
            CodingHostConfig.Restore(dataRoot(), written.Previous);
        }

        return Task.CompletedTask;
    }

    // Flags and the plan hash only: no repository id, no address.
    private static string AuditPayload(bool enabled, bool hasRepo, bool hasEmail, string checks, string planHash)
    {
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream))
        {
            w.WriteStartObject();
            w.WriteString("step", StepId);
            w.WriteBoolean("enabled", enabled);
            w.WriteBoolean("repoSet", hasRepo);
            w.WriteBoolean("addressSet", hasEmail);
            w.WriteString("checks", checks);
            w.WriteString("planHash", planHash);
            w.WriteEndObject();
        }

        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }
}
