using Bazaar.Contracts.Wire;
using Bazaar.Degradation;
using Bazaar.Server.Constellation.Memory.Tools;
using Bazaar.Server.Constellation.Memory.Trust;
using Bazaar.Server.Constellation.Memory.Write;
using Bazaar.Server.Hive.Abstractions;
using Bazaar.Server.Hive.Settings;
using Bazaar.Server.Modules.Health;
using Bazaar.Server.Settings;
using Bazaar.Server.Vault.Access;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Hive;

/// <summary>
/// Hive Mind (docs/design/25-company-systems-knowledge.md WP7, docs/design/08-memory-system.md section 6) as a Bazaar Component.
/// Host composition is the only caller of <see cref="AddServices"/>. Its SQL is the <c>hive</c> migration namespace, embedded in the
/// Postgres provider assembly (Bazaar.Server.Hive.Postgres) under <c>Sql/components/hive</c>, which the host's migration source reads.
/// </summary>
/// <remarks>
/// Memory and Vault are soft dependencies: <see cref="HiveCopyService"/> writes through <see cref="IMemoryBatchSink"/> and reads
/// through <see cref="IHiveNoteReader"/>, which those components provide. Without Constellation the grant store, ledger and policy
/// still resolve, and every copy is refused as unavailable instead of failing (docs/design/BAZAAR-COMPONENTS.md section 4.3). The stores here are in-memory; the
/// Postgres provider (Bazaar.Server.Hive.Postgres, <c>AddBazaarHivePostgres</c>) replaces them when the host composes it.
/// </remarks>
public sealed class HiveComponent : ICdaxModule
{
    /// <summary>Configuration section that binds <see cref="HiveCopyOptions"/>.</summary>
    public const string SectionName = "Bazaar:Hive";

    /// <summary>Migration namespace and history key for this component's SQL. Equals <see cref="ComponentManifest.MigrationNamespace"/>.</summary>
    public const string MigrationProvider = "hive";

    public static ComponentManifest ManifestDefinition { get; } = new(
        Id: "hive",
        Version: "0.1.0",
        Kind: ComponentKind.Feature,
        DependsOn: [],
        Provides: ["feature:hive"],
        SoftDependsOn: ["constellation", "vault", "degradation"],
        Description: "Hive Mind: copies procedural and failure lessons between projects under owner grants, with the grants stored in Postgres.",
        Tags: ["memory", "company"]);

    public ComponentManifest Manifest => ManifestDefinition;

    public void AddServices(IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddModuleHealth(Manifest);
        ArgumentNullException.ThrowIfNull(configuration);

        services.TryAddSingleton(ReadOptions(configuration.GetSection(SectionName)));

        // The grant matrix and allowed kinds are install settings (doc 08 settings table). Settings win; with no settings store the
        // Postgres provider replaces this default when composed. A host with neither gets fail-closed stand-ins (nothing transfers,
        // health names the missing database), never an in-memory store (owner, 2026-12-06).
        services.TryAddEnumerable(ServiceDescriptor.Singleton<ISettingContribution, HiveSettingContribution>());
        services.TryAddSingleton<IHiveGrantStore>(sp =>
            sp.GetService<ISettingStore>() is { } settings
                ? new SettingsHiveGrantStore(settings)
                : new UnavailableHiveGrantStore(HiveDegradation.Report(sp, "grant-store")));
        services.TryAddSingleton<IHiveKindSource>(sp =>
            sp.GetService<ISettingStore>() is { } settings
                ? new SettingsHiveKindSource(settings)
                : new OptionsHiveKindSource(sp.GetRequiredService<HiveCopyOptions>()));
        services.TryAddSingleton<IHiveCopyLedger>(sp => new UnavailableHiveCopyLedger(HiveDegradation.Report(sp, "copy-ledger")));

        // Reads Hive copies for reuse and deprecation. Needs the memory component's IMemoryVault; without it the copy service
        // fails to resolve with a message naming IHiveNoteReader. Maintenance reads hive/** without any membership, so an empty
        // membership is enough when the host registers no IVaultAccess; agents are denied there (no Hive target source).
        services.TryAddSingleton<IHiveNoteReader>(sp => new MemoryVaultHiveNoteReader(
            sp.GetService<IMemoryVault>() ?? throw new InvalidOperationException(
                "IHiveNoteReader needs IMemoryVault, which the memory component registers when Memory:Vault:RepoPath is set."),
            sp.GetService<IVaultAccess>() ?? new VaultPathAccess(
                new StaticProjectMembership(new Dictionary<string, ProjectMembers>()))));

        services.TryAddSingleton<IHiveGrantPolicy>(sp => new HiveGrantPolicy(
            sp.GetRequiredService<IHiveGrantStore>(),
            sp.GetRequiredService<HiveCopyOptions>(),
            sp.GetRequiredService<IHiveKindSource>()));
        services.TryAddSingleton<IHiveGrantApprovals, DenyAllHiveGrantApprovals>();
        services.TryAddSingleton<IHiveGrantWireHandler>(sp => new HiveGrantWireHandler(sp.GetRequiredService<IHiveGrantApprovals>()));
        services.AddSingleton<IWireRequestHandler>(sp => new HiveGrantWireRequestHandler(WireTypes.HiveGrantSet, sp.GetRequiredService<IHiveGrantWireHandler>()));
        services.AddSingleton<IWireRequestHandler>(sp => new HiveGrantWireRequestHandler(WireTypes.HiveGrantRevoke, sp.GetRequiredService<IHiveGrantWireHandler>()));
        services.TryAddSingleton(sp => new HiveGrantApplier(
            sp.GetRequiredService<IHiveGrantStore>(),
            sp.GetRequiredService<HiveCopyService>()));
        services.TryAddSingleton(sp => new HiveCopyService(
            sp.GetRequiredService<IHiveGrantPolicy>(),
            sp.GetRequiredService<IHiveGrantStore>(),
            sp.GetRequiredService<IHiveCopyLedger>(),
            sp.GetRequiredService<IHiveNoteReader>(),
            sp.GetOptional<IMemoryBatchSink>("hive", "copy") ?? new UnavailableMemoryBatchSink(),
            sp.GetRequiredService<HiveCopyOptions>(),
            sp.GetService<TimeProvider>(),
            sp.GetRequiredService<IHiveKindSource>()));

        // Nightly batch (doc 25, Hive Mind): submits new eligible lessons, then runs the release sweep. The candidate source is the seam
        // for the lesson enumerator; the shipped one returns none, so the job only releases. Resolved on each pass, like the copy service.
        services.TryAddSingleton(ReadBatchOptions(configuration.GetSection(SectionName)));
        services.TryAddSingleton<IHiveCandidateSource>(_ => new NoHiveCandidateSource());
        services.TryAddSingleton(sp => new HiveBatchRunner(
            sp.GetRequiredService<HiveCopyService>(),
            sp.GetRequiredService<IHiveCandidateSource>()));
        services.AddHostedService(sp => new HiveBatchService(
            () => sp.GetRequiredService<HiveBatchRunner>(),
            sp.GetRequiredService<HiveBatchOptions>(),
            sp.GetService<TimeProvider>(),
            sp.GetService<Microsoft.Extensions.Logging.ILogger<HiveBatchService>>()));
    }

    /// <summary>
    /// Reads the batch schedule. <c>Bazaar:Hive:BatchInterval</c> is a time span from 00:01:00 to 7 days; absent means nightly (24 hours).
    /// A value that does not parse, or falls outside that range, fails at start.
    /// </summary>
    internal static HiveBatchOptions ReadBatchOptions(IConfigurationSection section)
    {
        if (section["BatchInterval"] is not { Length: > 0 } text)
        {
            return HiveBatchOptions.Default;
        }

        if (!TimeSpan.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var interval)
            || interval < HiveBatchOptions.MinInterval
            || interval > HiveBatchOptions.MaxInterval)
        {
            throw new InvalidOperationException($"{SectionName}:BatchInterval must be a time span from 00:01:00 to 7.00:00:00.");
        }

        return new HiveBatchOptions(interval);
    }

    /// <summary>
    /// Reads the operator options. Absent keys keep the defaults of <see cref="HiveCopyOptions"/> (30 review days, procedure and
    /// failure kinds, copies capped at T2). A value that does not parse fails at start, so a typo never loosens a limit.
    /// </summary>
    internal static HiveCopyOptions ReadOptions(IConfigurationSection section)
    {
        var options = new HiveCopyOptions();

        if (section["ReviewDays"] is { Length: > 0 } days)
        {
            if (!int.TryParse(days, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var parsed)
                || parsed is < 0 or > 365)
            {
                throw new InvalidOperationException($"{SectionName}:ReviewDays must be a whole number from 0 to 365.");
            }

            options = options with { ReviewDays = parsed };
        }

        var kindChildren = section.GetSection("AllowedKinds").GetChildren().Select(c => c.Value).ToList();
        if (kindChildren.Count > 0)
        {
            var kinds = new HashSet<HiveKind>();
            foreach (var name in kindChildren)
            {
                if (!HiveKinds.TryParse(name, out var kind))
                {
                    throw new InvalidOperationException(
                        $"{SectionName}:AllowedKinds holds '{name}'. Use procedure, failure or technical-fact.");
                }

                kinds.Add(kind);
            }

            options = options with { AllowedKinds = kinds };
        }

        if (section["WriterAgentId"] is { Length: > 0 } writer)
        {
            options = options with { WriterAgentId = writer };
        }

        if (section["MaxCopyTier"] is { Length: > 0 } tier)
        {
            if (!Enum.TryParse<MemoryTier>(tier, ignoreCase: true, out var parsedTier) || !Enum.IsDefined(parsedTier))
            {
                throw new InvalidOperationException($"{SectionName}:MaxCopyTier '{tier}' is not a memory tier name.");
            }

            // Copies never promote themselves (doc 25), so T2 is a floor of protection: the setting may only lower the cap.
            if (parsedTier > MemoryTier.AgentVerified)
            {
                throw new InvalidOperationException($"{SectionName}:MaxCopyTier may not be above {MemoryTier.AgentVerified}.");
            }

            options = options with { MaxCopyTier = parsedTier };
        }

        return options;
    }
}

/// <summary>Stands in for the memory writer when Constellation is not installed: every commit is refused, so a copy answers "unavailable".</summary>
internal sealed class UnavailableMemoryBatchSink : IMemoryBatchSink
{
    public Task<MemoryCommitResult> CommitAsync(MemoryBatch batch, CancellationToken ct) =>
        Task.FromResult(MemoryCommitResult.Failure("memory is unavailable: the constellation module is not installed"));
}
