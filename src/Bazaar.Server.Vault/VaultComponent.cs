using Bazaar.Degradation;
using Bazaar.RyuseiFuda.Orrery;
using Bazaar.Server.Git;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Projects;
using Bazaar.Server.Vault.Data;
using Bazaar.Server.Vault.Events;
using Bazaar.Server.Vault.Git;
using Bazaar.Server.Vault.Index;
using Bazaar.Server.Vault.Reads;
using Bazaar.Server.Vault.Search;
using Bazaar.Server.Vault.Writes;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Vault;

/// <summary>
/// The Vault as a Bazaar Component (docs/design/18-vault.md, docs/design/BAZAAR-COMPONENTS.md). Markdown files with wiki-links in a
/// git repo are the source of truth; Postgres only indexes them. The component owns the Vault data, write, index and link
/// code. The git engine is a provider (<c>Bazaar.Server.Vault.Git</c>), so this component is engine-neutral.
/// </summary>
/// <remarks>
/// Registers the read side (<c>AddBazaarVaultSearch</c>) and the writer. The indexer and link resolver have no
/// registration in the host yet; add it here when it lands, so the component stays the single owner of its services.
/// </remarks>
public sealed class VaultComponent : ICdaxModule
{
    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "vault",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        SoftDependsOn: ["git", "projects", "ryusei"],
        Provides: ["feature:vault"],
        // Soft: the git provider is the Vault's engine. Without it the writer and the index are unavailable, and reads and search still work
        // (docs/design/BAZAAR-COMPONENTS.md section 4.3).
        Description: "Stores and indexes Markdown notes with wiki-links in a git repo, with Postgres holding only the index.",
        Tags: ["vault", "memory"]);

    public ComponentManifest Manifest => ManifestDefinition;

    /// <summary>The Vault id the index and search are keyed by (shared with the Memory component's key).</summary>
    public const string VaultIdKey = "Memory:Vault:VaultId";

    // TODO(component): the vault migrations (common/0009_vault.sql and later vault tables) move to migration namespace "vault"
    // once agent/wp-migration-namespaces merges. Until then the SQL stays in common/.
    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        // Read side: hybrid search, link expansion and body fetch (GET /vault/search). Needs the IVaultSearchStore the host composes (AddBazaarVaultPostgres).
        services.AddBazaarVaultSearch();
        AddWriter(services, configuration);
        // Page writes (doc 18) are the writer itself: forward the one VaultWriter instance, so the vault lane stays single.
        // Resolving fails until the host registers a VaultWriter, like the other write-side services.
        services.TryAddSingletonOrUnavailable<IVaultPageWriter>(
            ManifestDefinition.Id,
            "write",
            [typeof(IGitProvider)],
            sp => (IVaultPageWriter?)sp.GetService<VaultWriter>() ?? new UnavailableVaultWriter(_noVaultConfigured),
            part => new UnavailableVaultWriter(part));
    }

    // Before setup writes the default Vault there is no VaultWriter; a service that only takes the writer (the Souls charter writer, so the Talent Pool, so the
    // optional team setup step) must still resolve at host start and fail only when it writes (doc 45 section 1.15 and 1.15a, doc 18).
    private static readonly DegradedPart _noVaultConfigured = new(ManifestDefinition.Id, "write", ["Memory:Vault:RepoPath"]);

    // The Vault's writer, over the main checkout. It resolves IGitProvider, which the Vault Git provider component
    // (Bazaar.Server.Vault.Git) registers; the host composes that provider. The install-level keys are the Memory
    // component's (Memory:Vault:*), kept as they are so no host configuration changes; Memory validates them and fails
    // fast, this registers nothing until all three are set.
    private static void AddWriter(IServiceCollection services, IConfiguration configuration)
    {
        var repoPath = configuration["Memory:Vault:RepoPath"];
        var writerName = configuration["Memory:Vault:WriterName"];
        var writerEmail = configuration["Memory:Vault:WriterEmail"];
        if (string.IsNullOrWhiteSpace(repoPath) || string.IsNullOrWhiteSpace(writerName) || string.IsNullOrWhiteSpace(writerEmail))
        {
            return;
        }

        // The index follows the writer (doc 18, "Indexing"): every landed commit catches the index up, and startup catches up
        // to HEAD. It needs the Vault id (Memory:Vault:VaultId); without one there is nothing to index for, so no observer.
        if (Guid.TryParse(configuration[VaultIdKey], out var vaultId))
        {
            AddIndexing(services, vaultId, repoPath);
        }

        services.TryAddSingletonOrNull<VaultWriter>(
            ManifestDefinition.Id,
            "write",
            [typeof(IGitProvider)],
            sp => new VaultWriter(
                sp.GetRequiredService<IGitProvider>(),
                repoPath,
                new GitIdentity(writerName, writerEmail),
                ObserverFor(sp, repoPath)));
        services.TryAddSingletonOrUnavailable<IVaultWriter>(
            ManifestDefinition.Id,
            "write",
            [typeof(IGitProvider)],
            sp => sp.GetRequiredService<VaultWriter>(),
            part => new UnavailableVaultWriter(part));
        services.TryAddSingleton<IVaultPageReader>(_ => new VaultPageReader(repoPath));
        // The seam offline sync's Vault commit rule lands a device's commit through (doc 56 section 8, item 3). Null without the git
        // provider, so the rule is absent and Vault commits report ModuleUnavailable.
        services.TryAddSingletonOrNull<IVaultOfflineMergeEngine>(
            ManifestDefinition.Id,
            "offline-merge",
            [typeof(IGitProvider), typeof(IGitBranchWriter)],
            sp => new VaultOfflineMergeEngine(
                sp.GetRequiredService<VaultWriter>(),
                sp.GetRequiredService<IGitProvider>(),
                sp.GetRequiredService<IGitBranchWriter>(),
                repoPath));
    }

    private static CompositeVaultCommitObserver? ComposeObservers(IServiceProvider sp)
    {
        var composite = new CompositeVaultCommitObserver(sp.GetServices<IVaultCommitObserver>());
        return composite.IsEmpty ? null : composite;
    }

    // The writer's observer: the index catch-up, wrapped so RyuseiFuda hears about changed documents (doc 38). Without RyuseiFuda in
    // the host the wrapper is not built and the writer behaves as before.
    private static IVaultCommitObserver? ObserverFor(IServiceProvider sp, string repoPath)
    {
        var inner = ComposeObservers(sp);
        return sp.GetService<IServiceProviderIsService>()?.IsService(typeof(IRyuseiExternalEventSink)) == true
            ? new VaultChangeRyuseiObserver(
                inner,
                (oldSha, newSha, ct) => sp.GetRequiredService<IGitProvider>().DiffAsync(repoPath, oldSha, newSha, ct),
                () => sp.GetService<IRyuseiExternalEventSink>(),
                () => sp.GetService<IProjectStore>(),
                logger: sp.GetService<ILoggerFactory>()?.CreateLogger<VaultChangeRyuseiObserver>())
            : inner;
    }

    // The index's wiring: the indexer and IVaultCatchUp (TryAdd, so a host that registered them first keeps its own), the commit
    // observer the writer calls after each commit, and a startup catch-up to HEAD. The stores come from AddBazaarVaultPostgres,
    // which the host composes; they are resolved only when the observer or the catch-up runs.
    private static void AddIndexing(IServiceCollection services, Guid vaultId, string repoPath)
    {
        services.AddVaultIndexCatchUp();
        // An enumerable registration: the Twin adapter and any other follower add their own IVaultCommitObserver beside the index.
        // Without a need (no git provider) the index observer is a no-op, as the old null registration was.
        services.AddDegradationNeed(ManifestDefinition.Id, "index", typeof(IGitProvider));
        services.AddSingleton<IVaultCommitObserver>(sp =>
            sp.Missing(ManifestDefinition.Id, "index", [typeof(IGitProvider)]) is null
                ? new VaultIndexCommitObserver(sp.GetRequiredService<VaultIndexer>(), vaultId, repoPath)
                : NoVaultCommitObserver.Instance);
        services.AddHostedServiceOrIdle(
            ManifestDefinition.Id,
            "index",
            [typeof(IGitProvider)],
            sp => new VaultIndexStartupCatchUp(
                sp.GetRequiredService<IVaultCatchUp>(),
                sp.GetRequiredService<IGitProvider>(),
                vaultId,
                repoPath));
    }
}

/// <summary>
/// The stand-in for the Vault writers when the git provider is missing. Writes fail with <see cref="PartUnavailableException"/>, so nothing
/// is committed, while the Vault's reads and search keep working.
/// </summary>
internal sealed class UnavailableVaultWriter(DegradedPart part) : IVaultWriter, IVaultPageWriter
{
    /// <inheritdoc />
    public Task<VaultEditResult> SubmitAsync(VaultEditRequest request, CancellationToken ct) =>
        Task.FromException<VaultEditResult>(new PartUnavailableException(part));

    /// <inheritdoc />
    public Task<VaultEditResult> CreateDecisionAsync(DecisionDraft draft, CancellationToken ct) =>
        Task.FromException<VaultEditResult>(new PartUnavailableException(part));

    /// <inheritdoc />
    public Task<VaultPageResult> CreateOrUpdatePageAsync(VaultPageDraft draft, CancellationToken ct) =>
        Task.FromException<VaultPageResult>(new PartUnavailableException(part));
}
