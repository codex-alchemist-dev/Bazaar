using Bazaar.Degradation;
using Bazaar.Server.Constellation.Memory.GitVault;
using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Constellation.Memory.Write;
using Bazaar.Server.GeneticMemory.Abstractions;
using Bazaar.Server.Git;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Vault.Git;
using Bazaar.Server.Vault.Search;
using Bazaar.Server.Vault.Writes;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Constellation;

/// <summary>
/// Agent memory on the Vault, part of the Constellation module (docs/design/19-constellation-and-git-solar-system.md "Agent memory governance", docs/design/08-memory-system.md section 11, DECISIONS-LOG C38). It registers the Vault-backed
/// <see cref="IMemoryVault"/> and the memory <see cref="IMemoryBatchSink"/>, which is the same vault. The graph projection wraps
/// the sink when the graph store is registered. It does nothing until <c>Memory:Vault:RepoPath</c> is
/// set, and it fails fast at startup when the path is set but the rest of the configuration is incomplete.
/// </summary>
/// <remarks>
/// Configuration (install level, paths and identities are host facts, not registry settings):
/// <c>Memory:Vault:RepoPath</c> the Vault's main checkout;
/// <c>Memory:Vault:WorktreeRoot</c> where batch worktrees are made (default: a sibling folder <c>&lt;RepoPath&gt;.memory-worktrees</c>);
/// <c>Memory:Vault:WriterName</c> and <c>Memory:Vault:WriterEmail</c> the committer of merges (the writer);
/// <c>Memory:Vault:AuthorEmailFormat</c> the author email of a batch, with <c>{agent}</c> replaced by the agent id (doc 18, commit attribution);
/// <c>Memory:Vault:VaultId</c> the Vault id for lexical search (without it, search returns no candidates).
/// There is no default identity or domain.
/// </remarks>
public sealed partial class ConstellationComponent
{
    public const string RepoPathKey = "Memory:Vault:RepoPath";
    public const string WorktreeRootKey = "Memory:Vault:WorktreeRoot";
    public const string WriterNameKey = "Memory:Vault:WriterName";
    public const string WriterEmailKey = "Memory:Vault:WriterEmail";
    public const string AuthorEmailFormatKey = "Memory:Vault:AuthorEmailFormat";
    public const string MemoryVaultIdKey = "Memory:Vault:VaultId";

    private const string _agentToken = "{agent}";

    /// <summary>The policy entry for <c>gmt.propose_lesson</c>.</summary>
    public static ToolCapability GmtProposeLessonCapability { get; } = new(
        GmtToolNames.ProposeLesson,
        ToolTier.AutonomousWithNotice,
        CapabilityClass.Exec,
        SessionRoles.Actor,
        new RateRule(20, TimeSpan.FromHours(1)));

    private static void AddMemoryServices(IServiceCollection services, IConfiguration configuration)
    {
        var repoPath = configuration[RepoPathKey];
        if (string.IsNullOrWhiteSpace(repoPath))
        {
            return;
        }

        var writerName = Required(configuration, WriterNameKey);
        var writerEmail = Required(configuration, WriterEmailKey);
        var authorFormat = Required(configuration, AuthorEmailFormatKey);
        if (!authorFormat.Contains(_agentToken, StringComparison.Ordinal))
        {
            throw new InvalidOperationException($"{AuthorEmailFormatKey} must contain {_agentToken}.");
        }

        var worktreeRoot = configuration[WorktreeRootKey] is { Length: > 0 } configured
            ? configured
            : repoPath.TrimEnd('/', '\\') + ".memory-worktrees";
        var options = new GitMemoryVaultOptions(
            repoPath,
            worktreeRoot,
            agent => new GitIdentity(agent, authorFormat.Replace(_agentToken, agent, StringComparison.Ordinal)));
        Guid? vaultId = Guid.TryParse(configuration[MemoryVaultIdKey], out var parsed) ? parsed : null;

        // IGitProvider comes from the git module and IVaultWriter from the Vault module (both read the Memory:Vault:* host keys). Without
        // either, the memory vault answers "unavailable" instead of failing (docs/design/BAZAAR-COMPONENTS.md section 4.3).

        services.TryAddSingleton<IMemoryLexicalIndex>(sp => vaultId is { } id && sp.GetService<IVaultSearchService>() is { } search
            ? new VaultSearchLexicalIndex(search, id)
            : new NullMemoryLexicalIndex());
        services.TryAddSingletonOrUnavailable<IMemoryVault>(
            "constellation",
            "memory",
            [typeof(IGitProvider), typeof(IVaultWriter)],
            sp => new GitMemoryVault(
                sp.GetRequiredService<IGitProvider>(),
                sp.GetRequiredService<IVaultWriter>(),
                sp.GetRequiredService<IMemoryLexicalIndex>(),
                options),
            part => new UnavailableMemoryVault(part));

        // The write path is the Vault itself. The Constellation module decorates this registration with its graph sink
        // (Bazaar.Server.Constellation, AddMemoryGraphProjection) after every component has registered, so the order of
        // component start-up does not matter and this module never references Constellation.
        services.TryAddSingleton<IMemoryBatchSink>(sp => sp.GetRequiredService<IMemoryVault>());

        // Genetic Memory Transfer (doc 25 WP9) writes accepted lessons through the memory sink.
        services.TryAddSingleton<IGmtSecretScanner, GmtSecretScanner>();

        // Policy entry for the [PROPOSED] gmt.propose_lesson tool (doc 15: a tool with no capability fails closed). It only records a
        // lesson for review, so it is autonomous with a notice, actor sessions only, and capped per hour.
        services.AddSingleton(GmtProposeLessonCapability);
        services.TryAddSingleton<IGmtLessonWriter>(sp => new GmtLessonWriter(sp.GetRequiredService<IMemoryBatchSink>()));
    }

    private static string Required(IConfiguration configuration, string key) =>
        configuration[key] is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"{key} is required when {RepoPathKey} is set.");
}
