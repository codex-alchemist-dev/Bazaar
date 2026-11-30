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

namespace Bazaar.Server.SealedVault;

/// <summary>
/// The sealed Vault module (doc 61 "Vault adoption", PROPOSED). When <c>Bazaar:SealedVault:Enabled</c> is true it replaces the registered
/// <see cref="IGitProvider"/> with a <see cref="SealedGitProvider"/> that decorates it. Off by default until the plaintext import has been run.
/// </summary>
/// <remarks>
/// Configuration: <c>Bazaar:SealedVault:Enabled</c> (default false); <c>Bazaar:SealedVault:Name</c> the sealed repo name (scope
/// <c>vault:&lt;Name&gt;</c>); <c>Bazaar:SealedVault:MountRoot</c> the encrypted volume (doc 63) or tmpfs folder for the plaintext mount;
/// <c>Bazaar:SealedVault:ImportFrom</c> an optional plaintext checkout to import once (verify, then wipe). The repo and worktree paths are the
/// memory component's (<c>Memory:Vault:RepoPath</c>, <c>Memory:Vault:WorktreeRoot</c>) and must lie inside the mount root. Any missing or
/// unsafe value fails the start. <c>Bazaar:SealedVault:MountRootAttested</c> (default false) is the operator's attestation that the mount root
/// is the encrypted volume; without it only a detected tmpfs is accepted. <c>Bazaar:SealedVault:AdoptStaleMount</c> (default false) reseals a
/// crashed mount whose refs are not sealed instead of refusing it. Disabled, the start is refused while a mount marker sits next to the Vault
/// path. Only unkeyed <see cref="IGitProvider"/> registrations made before this component runs are decorated; a keyed one, or one added later,
/// is not, and must not point at the Vault path.
/// </remarks>
public sealed class SealedVaultComponent : ICdaxModule
{
    public const string EnabledKey = "Bazaar:SealedVault:Enabled";
    public const string NameKey = "Bazaar:SealedVault:Name";
    public const string MountRootKey = "Bazaar:SealedVault:MountRoot";
    public const string ImportFromKey = "Bazaar:SealedVault:ImportFrom";
    public const string MountRootAttestedKey = "Bazaar:SealedVault:MountRootAttested";
    public const string AdoptStaleMountKey = "Bazaar:SealedVault:AdoptStaleMount";

    /// <summary>The development opt-out the data volume already uses (doc 63 section 8). It also excuses a Development host from the sealed Vault requirement; it is honoured only with <c>DOTNET_ENVIRONMENT=Development</c>.</summary>
    public const string DevOptOutKey = "Bazaar:Host:DataVolume:DevOptOut";

    /// <summary>The refusal reason a production start with a Vault and no sealed Vault is stopped with.</summary>
    public const string RefusalReason = "sealed_vault_not_enabled";

    /// <summary>The audit kind written at every start that uses the Development opt-out.</summary>
    public const string DevOptOutAuditKind = "sealvault.dev_opt_out";

    // SealedGitRepo.MountMarkerSuffix: the marker next to a folder a sealed mount owns.
    private const string _markerSuffix = ".bazaar-sealed-mount";

    // The memory component's keys (MemoryComponent.RepoPathKey and WorktreeRootKey); this module cannot reference it.
    private const string _repoPathKey = "Memory:Vault:RepoPath";
    private const string _worktreeRootKey = "Memory:Vault:WorktreeRoot";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "sealed-vault",
        Version: "0.1.0",
        Kind: ComponentKind.Provider,
        // Hard: the vault and libgit2 providers register the engine this decorates (start order); sealed-storage holds the audit sink the Development opt-out must write (an unaudited opt-out is refused), so the module is meaningless without it.
        DependsOn: ["vault", "vault.git.libgit2", "sealed-storage"],
        // Without sealed-git the Vault git calls refuse (fail closed, never plaintext); constellation only supplies Memory:Vault:* keys; git owns the IGitProvider it decorates.
        SoftDependsOn: ["sealed-git", "constellation", "git"],
        Provides: ["security:sealed-vault"],
        Description: "Seals the Vault git repository at rest by wrapping its git provider in a sealed decorator; off until enabled.",
        Tags: ["vault", "security", "provider"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);
        if (!bool.TryParse(configuration[EnabledKey], out var enabled) || !enabled)
        {
            RefuseDisabledStartOverAMount(configuration);
            RefuseUnsealedVaultInProduction(configuration);
            if (UsesDevOptOut(configuration))
            {
                services.AddHostedService<SealedVaultDevOptOutAudit>();
            }

            return;
        }

        // Setup enables the sealed Vault on every production install, but the Vault repo path is an install fact (doc 08 host configuration)
        // that setup does not choose. With no Vault configured there is no plaintext to seal, so the start must not fail: the stores stay
        // loaded, and the guard above still refuses a Vault that is configured later without being sealed.
        if (configuration[_repoPathKey] is not { Length: > 0 })
        {
            return;
        }

        var repoPath = Required(configuration, _repoPathKey);
        var worktreeRoot = configuration[_worktreeRootKey] is { Length: > 0 } configured
            ? configured
            : repoPath.TrimEnd('/', '\\') + ".memory-worktrees";
        var options = new SealedVaultOptions(
            Required(configuration, NameKey),
            Required(configuration, MountRootKey),
            repoPath,
            worktreeRoot,
            configuration[ImportFromKey] is { Length: > 0 } import ? import : null,
            Flag(configuration, AdoptStaleMountKey)).Normalised();
        var attested = Flag(configuration, MountRootAttestedKey);

        var engines = services.Where(d => d.ServiceType == typeof(IGitProvider) && !d.IsKeyedService).ToList();
        var engine = engines.LastOrDefault()
            ?? throw new InvalidOperationException($"{EnabledKey} is true but no IGitProvider is registered; the sealed Vault needs the memory Vault ({_repoPathKey}).");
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
            CreateEngine(sp, engine),
            sp.GetRequiredService<ISealedGitRepoFactory>().Open(options.Name),
            options,
            sp.GetRequiredService<ISealAuditSink>(),
            sp.GetService<IMountRootVerifier>() ?? new ProcMountsRootVerifier(attested)));
        services.AddSingleton<IGitProvider>(sp => sp.Missing(ManifestDefinition.Id, "sealed-git", needs) is { } part
            ? new UnavailableSealedGitProvider(CreateEngine(sp, engine), options, part)
            : sp.GetRequiredService<SealedGitProvider>());
        services.AddSingleton<ISealedVault>(sp => sp.GetRequiredService<IGitProvider>() as ISealedVault
            ?? sp.GetRequiredService<SealedGitProvider>());
    }

    /// <summary>
    /// A sealed mount left at the Vault path (its marker exists) would be used as a plain repo by the unsealed engine, so its commits would never be
    /// sealed and its plaintext would stay. Disabling the sealed Vault while a mount (or a crashed one) is there fails the start.
    /// </summary>
    private static void RefuseDisabledStartOverAMount(IConfiguration configuration)
    {
        if (configuration[_repoPathKey] is not { Length: > 0 } repoPath)
        {
            return;
        }

        var worktreeRoot = configuration[_worktreeRootKey] is { Length: > 0 } configured ? configured : repoPath.TrimEnd('/', '\\') + ".memory-worktrees";
        foreach (var folder in new[] { repoPath, worktreeRoot })
        {
            var marker = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder)) + _markerSuffix;
            if (File.Exists(marker))
            {
                throw new InvalidOperationException(
                    $"{EnabledKey} is false but {folder} is a sealed Vault mount (marker {marker}). Enable the sealed Vault so it is checked and wiped, "
                    + "or export the sealed repo deliberately; the start is refused so the plaintext is not used unsealed.");
            }
        }
    }

    /// <summary>
    /// Doc 61 and DECISIONS-LOG round 30 (owner, DECIDED): Soul charters and agent memory are never plaintext on disk. They live in the Vault
    /// repo, so a host that has a Vault (<c>Memory:Vault:RepoPath</c>) and no sealed Vault is refused with <see cref="RefusalReason"/>.
    /// The only way past it is the Development opt-out, which needs <c>DOTNET_ENVIRONMENT=Development</c> and is audited at every start.
    /// </summary>
    private static void RefuseUnsealedVaultInProduction(IConfiguration configuration)
    {
        if (configuration[_repoPathKey] is not { Length: > 0 } || UsesDevOptOut(configuration))
        {
            return;
        }

        throw new InvalidOperationException(
            $"{RefusalReason}: {EnabledKey} is not true, so the Vault at {_repoPathKey} would hold Soul charters and agent memory in plaintext. "
            + $"Set {EnabledKey}=true with {NameKey} and {MountRootKey} (setup writes them), or, on a Development host only, set {DevOptOutKey}=true (doc 61, DECISIONS-LOG round 30).");
    }

    private static bool UsesDevOptOut(IConfiguration configuration) =>
        Flag(configuration, DevOptOutKey)
        && string.Equals(Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT"), "Development", StringComparison.OrdinalIgnoreCase);

    private static bool Flag(IConfiguration configuration, string key) => bool.TryParse(configuration[key], out var value) && value;

    private static IGitProvider CreateEngine(IServiceProvider sp, ServiceDescriptor descriptor) =>
        descriptor.ImplementationInstance as IGitProvider
        ?? (descriptor.ImplementationFactory is { } factory
            ? (IGitProvider)factory(sp)
            : (IGitProvider)ActivatorUtilities.CreateInstance(sp, descriptor.ImplementationType!));

    private static string Required(IConfiguration configuration, string key) =>
        configuration[key] is { Length: > 0 } value
            ? value
            : throw new InvalidOperationException($"{key} is required when {EnabledKey} is true.");
}
