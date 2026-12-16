using Bazaar.Degradation;
using Bazaar.Server.Git;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.SealedGit;
using Bazaar.Server.SealedStorage;
using Bazaar.Server.Vault.Git;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.SealedVault;

/// <summary>
/// The sealed Vault module (doc 61 "Vault adoption"). Whenever a Vault is configured (<c>Memory:Vault:RepoPath</c>) it replaces the registered
/// <see cref="IGitProvider"/> with a <see cref="SealedGitProvider"/> that decorates it. There is no switch: the Vault is always sealed.
/// </summary>
/// <remarks>
/// Configuration: <c>Bazaar:SealedVault:Name</c> the sealed repo name (scope <c>vault:&lt;Name&gt;</c>, default <c>company</c>);
/// <c>Bazaar:SealedVault:MountRoot</c> (required) the encrypted volume (doc 63) or tmpfs folder for the running mount. The repo and worktree
/// paths are the memory component's (<c>Memory:Vault:RepoPath</c>, <c>Memory:Vault:WorktreeRoot</c>) and must lie inside the mount root. Any
/// missing or unsafe value fails the start. <c>Bazaar:SealedVault:MountRootAttested</c> (default false) is the operator's attestation that the
/// mount root is the encrypted volume; without it only a detected tmpfs is accepted. <c>Bazaar:SealedVault:AdoptStaleMount</c> (default false)
/// reseals a crashed mount whose refs are not sealed instead of refusing it. Only unkeyed <see cref="IGitProvider"/> registrations made before
/// this component runs are decorated; a keyed one, or one added later, is not, and must not point at the Vault path.
/// </remarks>
public sealed class SealedVaultComponent : ICdaxModule
{
    public const string NameKey = "Bazaar:SealedVault:Name";
    public const string MountRootKey = "Bazaar:SealedVault:MountRoot";
    public const string MountRootAttestedKey = "Bazaar:SealedVault:MountRootAttested";
    public const string AdoptStaleMountKey = "Bazaar:SealedVault:AdoptStaleMount";

    /// <summary>The host data root; the default mount root and Vault path sit under it.</summary>
    public const string DataRootKey = "Bazaar:Host:DataRoot";

    /// <summary>The default mount root folder under the data root (<c>vault-mount</c>).</summary>
    public const string DefaultMountFolder = "vault-mount";

    /// <summary>The default Vault folder inside the mount root (<c>vault</c>).</summary>
    public const string DefaultRepoFolder = "vault";

    // The memory component's keys (MemoryComponent.RepoPathKey and WorktreeRootKey); this module cannot reference it.
    private const string _repoPathKey = "Memory:Vault:RepoPath";
    private const string _worktreeRootKey = "Memory:Vault:WorktreeRoot";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sealed-vault",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        // Hard: the vault and libgit2 providers register the engine this decorates (start order); sealed-storage holds the audit sink every mount and refusal is written to.
        DependsOn: ["vault", "vault.git.libgit2", "sealed-storage"],
        // Without sealed-git the Vault git calls refuse (fail closed, never plaintext); constellation only supplies Memory:Vault:* keys; git owns the IGitProvider it decorates.
        SoftDependsOn: ["sealed-git", "constellation", "git"],
        Provides: ["security:sealed-vault"],
        Description: "Seals the Vault git repository at rest by wrapping its git provider in a sealed decorator.",
        Tags: ["vault", "security", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    /// <summary>The degraded part name of the Vault (module <c>sealed-vault</c>, part <c>vault</c>).</summary>
    public const string VaultPart = "vault";

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);
        // The Vault lives under the mount root: Memory:Vault:RepoPath when the operator names one, else <data root>/vault-mount/vault, the
        // place setup's default Vault uses (doc 45 step 13a). With neither a repo path nor a data root there is no Vault and nothing to seal.
        var dataRoot = configuration[DataRootKey];
        var defaultMount = dataRoot is { Length: > 0 } ? Path.Combine(dataRoot, DefaultMountFolder) : null;
        var repoPath = configuration[_repoPathKey] is { Length: > 0 } configuredRepo
            ? configuredRepo
            : defaultMount is null ? null : Path.Combine(defaultMount, DefaultRepoFolder);
        if (repoPath is null)
        {
            services.AddModuleHealth(Manifest, UnavailableProbe(null));
            return;
        }

        var name = configuration[NameKey] is { Length: > 0 } configuredName ? configuredName : "company";
        var mountRoot = configuration[MountRootKey] is { Length: > 0 } configuredRoot ? configuredRoot : defaultMount;
        var engines = services.Where(d => d.ServiceType == typeof(IGitProvider) && !d.IsKeyedService).ToList();
        var engine = engines.LastOrDefault();

        // Degrade, never fail (BAZAAR-COMPONENTS 4.3). Without an engine or a mount root nothing can be sealed, so the Vault is unavailable:
        // every call refuses and nothing is read or written in the clear (the Vault is always sealed, #2832).
        var degraded = engine is null
            ? new DegradedPart(ManifestDefinition.Id, VaultPart, ["IGitProvider (no git engine installed)"])
            : mountRoot is null
                ? new DegradedPart(ManifestDefinition.Id, VaultPart, ["a mount root (Bazaar:SealedVault:MountRoot or Bazaar:Host:DataRoot)"])
                : null;
        services.AddModuleHealth(Manifest, UnavailableProbe(degraded));
        if (degraded is not null)
        {
            foreach (var descriptor in engines)
            {
                // The plaintext engine goes too, so no caller can resolve it around the Vault refusal.
                services.Remove(descriptor);
            }

            services.AddSingleton<IGitProvider>(new UnavailableSealedGitProvider(null, null, name, repoPath, degraded));
            services.AddSingleton<ISealedVault>(sp => sp.GetRequiredService<IGitProvider>() as ISealedVault
                ?? throw new InvalidOperationException("The unavailable Vault stand-in must implement ISealedVault."));
            services.AddHostedService(sp => new UnavailableVaultNotice(sp.GetService<ILogger<UnavailableVaultNotice>>(), degraded));
            return;
        }

        var worktreeRoot = configuration[_worktreeRootKey] is { Length: > 0 } configured
            ? configured
            : repoPath.TrimEnd('/', '\\') + ".memory-worktrees";
        var options = new SealedVaultOptions(name, mountRoot!, repoPath, worktreeRoot, Flag(configuration, AdoptStaleMountKey)).Normalised();
        var attested = Flag(configuration, MountRootAttestedKey);

        foreach (var descriptor in engines)
        {
            // Every unkeyed registration goes, so no caller can resolve the plaintext engine around the seal.
            services.Remove(descriptor);
        }

        // The sealed services come from other modules (sealed-git, sealed-storage), resolved at first use. When any is missing the
        // Vault git calls refuse instead of running unsealed (BAZAAR-COMPONENTS.md 4.3); calls on other repositories pass through.
        Type[] needs = [typeof(ISealedGitRepoFactory), typeof(ISealAuditSink)];
        services.AddDegradationNeed(ManifestDefinition.Id, "sealed-git", needs);
        services.AddSingleton(sp => new SealedGitProvider(
            CreateEngine(sp, engine!),
            sp.GetRequiredService<ISealedGitRepoFactory>().Open(options.Name),
            options,
            sp.GetRequiredService<ISealAuditSink>(),
            sp.GetService<IMountRootVerifier>() ?? new ProcMountsRootVerifier(attested)));
        services.AddSingleton<IGitProvider>(sp => sp.Missing(ManifestDefinition.Id, "sealed-git", needs) is { } part
            ? new UnavailableSealedGitProvider(CreateEngine(sp, engine!), options, options.Name, options.RepoPath, part)
            : sp.GetRequiredService<SealedGitProvider>());
        if (configuration["Memory:Vault:WriterName"] is { Length: > 0 } writerName && configuration["Memory:Vault:WriterEmail"] is { Length: > 0 } writerEmail)
        {
            services.AddHostedService(sp => new SealedVaultFirstCommit(sp.GetRequiredService<IGitProvider>(), options, new GitIdentity(writerName, writerEmail)));
        }

        services.AddSingleton<ISealedVault>(sp => sp.GetRequiredService<IGitProvider>() as ISealedVault
            ?? sp.GetRequiredService<SealedGitProvider>());
    }

    /// <summary>
    /// Health for the Vault: NotWired while the unavailable stand-in is in use, named with the reason so the report says why
    /// (no git engine, or no mount root).
    /// </summary>
    private static ModuleProbe UnavailableProbe(DegradedPart? degraded) =>
        new(degraded is null ? VaultPart : VaultPart + ": " + degraded.Reason, (sp, _) =>
            ValueTask.FromResult(sp.GetService<IGitProvider>() is UnavailableSealedGitProvider ? ProbeOutcome.NotWired : ProbeOutcome.Ok));

    private static bool Flag(IConfiguration configuration, string key) => bool.TryParse(configuration[key], out var value) && value;

    private static IGitProvider CreateEngine(IServiceProvider sp, ServiceDescriptor descriptor) =>
        descriptor.ImplementationInstance as IGitProvider
        ?? (descriptor.ImplementationFactory is { } factory
            ? (IGitProvider)factory(sp)
            : (IGitProvider)ActivatorUtilities.CreateInstance(sp, descriptor.ImplementationType!));
}
