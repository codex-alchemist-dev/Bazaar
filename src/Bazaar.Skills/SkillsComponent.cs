using Bazaar.Approvals;
using Bazaar.Degradation;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Security.Policy;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Skills;

/// <summary>
/// The Skills module (docs/design/99-skills-module.md, PROPOSED): digest-bound skills with an owner-signed approval, off-by-default grants, an
/// index on the context assembler and the <c>skills.load</c> tool. It runs nothing in a skill and adds no channel between agents (sharing a skill is
/// a GC message). Optional: with it absent, bundle skill folders stay inert files. The Vault root comes from <c>Skills:VaultRepoPath</c>, falling back to
/// <c>Memory:Vault:RepoPath</c>; with neither, the module registers nothing but its health and settings.
/// </summary>
public sealed class SkillsComponent : ICdaxModule
{
    /// <summary>The manifest.</summary>
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "skills",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["agent-turns", "approvals"],
        Provides: ["feature:skills"],
        Description: "Digest-bound, owner-approved skills that agents with a grant can load on demand. Skill text only; nothing in a skill runs.",
        Tags: ["agents", "company"]);

    /// <summary>The policy entry (doc 15): a read of approved text, rate limited.</summary>
    public static ToolCapability LoadCapability { get; } = new(
        SkillsLoadTool.ToolName, ToolTier.Autonomous, CapabilityClass.Read, SessionRoles.Actor, new RateRule(120, TimeSpan.FromHours(1)));

    /// <inheritdoc />
    public ComponentManifest Manifest => ManifestDefinition;

    /// <inheritdoc />
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        services.AddModuleHealth(Manifest);
        services.AddSingleton<ISettingContribution, SkillsSettingContribution>();

        var root = configuration["Skills:VaultRepoPath"] is { Length: > 0 } own ? own : configuration["Memory:Vault:RepoPath"];
        if (root is not { Length: > 0 })
        {
            return;
        }

        services.TryAddSingleton(TimeProvider.System);
        // The Postgres provider replaces this. With no database the module degrades: nothing is granted, so no agent sees or loads a skill.
        services.TryAddSingleton<ISkillStore>(sp => new UnavailableSkillStore(DatabaseDegradation.Report(sp, SkillsDegradation.Module, "store", "Skills Postgres")));
        services.TryAddSingleton<ISkillFileSource>(_ => new FileSystemSkillFileSource(root));
        services.TryAddSingleton<ISkillSettings>(sp => sp.GetService<ISettingStore>() is { } store
            ? new RegistrySkillSettings(store)
            : new DefaultSkillSettings());
        services.TryAddSingleton(sp => new SkillService(
            sp.GetRequiredService<ISkillStore>(),
            sp.GetRequiredService<ISkillFileSource>(),
            sp.GetService<IOwnerSignatureVerifier>() ?? new UnavailableOwnerVerifier(),
            sp.GetRequiredService<ISkillSettings>(),
            sp.GetRequiredService<TimeProvider>(),
            sp.GetService<ILogger<SkillService>>() ?? NullLogger<SkillService>.Instance));

        services.AddSingleton(LoadCapability);
        services.AddSingleton(SkillsLoadTool.Definition);
        services.AddSingleton(sp => new ToolRegistration(SkillsLoadTool.ToolName, new SkillsLoadTool(sp.GetRequiredService<SkillService>())));
        services.AddSingleton<IContextSource>(sp => new SkillsContextSource(sp.GetRequiredService<SkillService>()));
    }
}
