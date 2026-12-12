using System.Text.Json;
using Bazaar.Contracts.Soul;
using Bazaar.Server.Agents.Data;
using Bazaar.Server.Agents.Scheduling;
using Bazaar.Server.Gateway.Postgres;
using Bazaar.Server.Souls;
using Bazaar.Server.Vms.Abstractions;
using Bazaar.Souls.Abstractions;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.TalentPool.Component;

/// <summary>Creates the agent row. Narrow port so the instantiation steps can be tested without the agent schema.</summary>
public interface IAgentCreator
{
    /// <summary>Creates an agent in the Created state and returns its id.</summary>
    Task<Guid> CreateAsync(string name, CancellationToken ct);
}

/// <summary>Appends a Soul version. Narrow port over the Soul version chain.</summary>
public interface ISoulVersionAppender
{
    /// <summary>Appends one version.</summary>
    Task AppendAsync(SoulVersionAppend append, CancellationToken ct);
}

/// <summary>Writes an agent's deny-by-default model policy. Narrow port over the gateway policy table.</summary>
public interface IAgentModelPolicyWriter
{
    /// <summary>Saves exactly these provider-qualified models as the agent's whitelist.</summary>
    Task SaveAsync(Guid agentId, IReadOnlyList<string> models, string changedBy, CancellationToken ct);
}

internal sealed class AgentRepositoryCreator(IAgentStore agents) : IAgentCreator
{
    public Task<Guid> CreateAsync(string name, CancellationToken ct) => agents.CreateAsync(name, soulVersionId: null, ct);
}

internal sealed class SoulVersionAppender(ISoulVersioning souls) : ISoulVersionAppender
{
    public async Task AppendAsync(SoulVersionAppend append, CancellationToken ct) => await souls.AppendAsync(append, ct).ConfigureAwait(false);
}

internal sealed class GatewayModelPolicyWriter(AgentModelPolicyRepository policy) : IAgentModelPolicyWriter
{
    // A turn names no route and falls back to the policy's default (doc 05, per-agent policy), so a hired agent needs one or its first
    // model call is denied with NoRoute. The manifest lists its preferred model first; that entry is the default.
    public async Task SaveAsync(Guid agentId, IReadOnlyList<string> models, string changedBy, CancellationToken ct) =>
        await policy.SaveAsync(agentId.ToString(), models, DefaultRouteFor(models), changedBy, ct).ConfigureAwait(false);

    internal static string? DefaultRouteFor(IReadOnlyList<string> models) => models.Count > 0 ? models[0] : null;
}

/// <summary>
/// Creates the agent for a released template through doc 07 Creation, as far as the Soul and runtime modules reach today:
/// the agent row, Soul version 1 (charter hash and preferences), the agent-to-Soul binding, and a deny-by-default model policy
/// that lists exactly the manifest's models. When a VM provisioner is registered (the Vms module), it then creates the agent's Windows
/// and Linux VM (doc 16). A provisioning problem is logged and does not undo the hire: the agent row, Soul and policy are already
/// saved, rethrowing would make a retry hire a second agent, and the provisioner is idempotent so the pair can be completed later.
/// Without a provisioner the hire works as before. GitHub App and email are created by their own modules on the agent-created
/// lifecycle step. Tool grants are recorded as preferences only; they take effect through the Tier 2 approval flow.
/// </summary>
public sealed partial class SoulTalentInstantiator(
    IAgentCreator agents,
    ISoulVersionAppender souls,
    ISoulBindingAdmin bindings,
    IAgentModelPolicyWriter modelPolicy,
    IAgentEnvironmentProvisioner? vmProvisioner = null,
    ILogger<SoulTalentInstantiator>? logger = null,
    ISoulCharterWriter? charters = null,
    IAgentToolGrantWriter? toolGrants = null,
    IHireOnboarding? onboarding = null) : ITalentInstantiator
{
    /// <inheritdoc />
    public async Task<string> CreateAgentAsync(TalentTemplate candidate, string actorId, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(candidate);
        var agentId = await agents.CreateAsync(candidate.Manifest.Name, ct).ConfigureAwait(false);
        var soulId = Guid.NewGuid();
        // The charter text is a Vault file (doc 07, Q7); the version row keeps its hash. Without a writer only the hash is recorded.
        var charterSha = charters is null
            ? SoulCharterHash.Compute(candidate.Manifest.Prompt)
            : await charters.WriteCharterAsync(agentId, candidate.Manifest.Prompt, actorId, ct).ConfigureAwait(false);
        var preferences = JsonSerializer.Serialize(
            new HirePreferences(candidate.HireKey, candidate.ContentSha, candidate.Manifest.ToolAllowlist),
            TalentJson.Default.HirePreferences);

        await souls.AppendAsync(
            new SoulVersionAppend(soulId, 0, charterSha, preferences, actorId, $"Hired from Talent Pool template {candidate.HireKey}", candidate.HireKey),
            ct).ConfigureAwait(false);
        await bindings.BindAsync(agentId, soulId, $"Talent Pool hire {candidate.HireKey}", ct).ConfigureAwait(false);
        await modelPolicy.SaveAsync(agentId, candidate.Manifest.ModelWhitelist, actorId, ct).ConfigureAwait(false);
        await GrantApprovedToolsAsync(agentId, candidate, actorId, ct).ConfigureAwait(false);
        await ProvisionVmsAsync(agentId, ct).ConfigureAwait(false);
        await BeginOnboardingAsync(agentId, ct).ConfigureAwait(false);
        return agentId.ToString();
    }

    // Reached only through TalentPoolService, which refuses a template whose tool list has no owner (Tier 2) approval, so these rows are
    // the approved list and nothing more. Without a writer the agent has no grants (fail closed); a failed write is logged and the hire stands.
    private async Task GrantApprovedToolsAsync(Guid agentId, TalentTemplate candidate, string actorId, CancellationToken ct)
    {
        if (toolGrants is null || candidate.Manifest.ToolAllowlist.Count == 0)
            return;
        try
        {
            foreach (var tool in candidate.Manifest.ToolAllowlist)
                await toolGrants.GrantAsync(agentId, tool, actorId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (logger is not null)
                LogToolGrantsThrew(logger, ex, agentId);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Agent {AgentId} was hired but its approved tool grants were not written; the agent has none until they are granted.")]
    private static partial void LogToolGrantsThrew(ILogger logger, Exception exception, Guid agentId);

    // Doc 06, "Onboarding of hired agents": the agent introduces itself before it takes cards. A failure is logged and the hire stands; the agent stays
    // Created, and a later start of the onboarding pass does not pick it up, so the owner sees it in the log. The call is idempotent.
    private async Task BeginOnboardingAsync(Guid agentId, CancellationToken ct)
    {
        if (onboarding is null)
            return;
        try
        {
            await onboarding.BeginAsync(agentId, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (logger is not null)
                LogOnboardingNotStarted(logger, ex, agentId);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Agent {AgentId} was hired but its onboarding did not start; it stays Created until onboarding is started for it.")]
    private static partial void LogOnboardingNotStarted(ILogger logger, Exception exception, Guid agentId);

    private async Task ProvisionVmsAsync(Guid agentId, CancellationToken ct)
    {
        if (vmProvisioner is null)
            return;
        try
        {
            var result = await vmProvisioner.ProvisionPairAsync(agentId, ct).ConfigureAwait(false);
            if (logger is null)
                return;
            foreach (var failure in result.Failures)
                LogVmNotProvisioned(logger, agentId, failure.Os, failure.Reason, failure.Message);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            if (logger is not null)
                LogVmProvisioningThrew(logger, ex, agentId);
        }
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "Agent {AgentId} was hired but its {Os} VM was not provisioned ({Reason}): {Message}")]
    private static partial void LogVmNotProvisioned(ILogger logger, Guid agentId, VmGuestOs os, VmProvisionFailureReason reason, string message);

    [LoggerMessage(Level = LogLevel.Error, Message = "Agent {AgentId} was hired but VM provisioning threw; the agent has no VM pair yet.")]
    private static partial void LogVmProvisioningThrew(ILogger logger, Exception exception, Guid agentId);
}
