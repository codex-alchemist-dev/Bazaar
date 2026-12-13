using Bazaar.Approvals.Postgres;
using Bazaar.Erasure.Postgres;
using Bazaar.Http.RateLimiting;
using Bazaar.Install.Postgres;
using Bazaar.Lucky.Kanban;
using Bazaar.Lucky.Postgres;
using Bazaar.Roles.Postgres;
using Bazaar.RyuseiFuda.Postgres;
using Bazaar.Sanitization;
using Bazaar.Search.Http;
using Bazaar.Server.AccountApproval.Postgres;
using Bazaar.Server.Agents.Postgres;
using Bazaar.Server.AgentSafety;
using Bazaar.Server.AgentSafety.Postgres;
using Bazaar.Server.Alerts.Postgres;
using Bazaar.Server.ArchiveSync.Postgres;
using Bazaar.Server.AuditReader.Postgres;
using Bazaar.Server.AuditSinks.Postgres;
using Bazaar.Server.AuditView.Postgres;
using Bazaar.Server.Blobs;
using Bazaar.Server.Blobs.Http;
using Bazaar.Server.Calendar.Postgres;
using Bazaar.Server.ColumnSeal.Postgres;
using Bazaar.Server.Community.Postgres;
using Bazaar.Server.Company.Http;
using Bazaar.Server.CompanyBuild.Postgres;
using Bazaar.Server.CompanyMemory.Postgres;
using Bazaar.Server.Components.Backup.Postgres;
using Bazaar.Server.Constellation;
using Bazaar.Server.Constellation.Memory;
using Bazaar.Server.Constellation.Memory.Context;
using Bazaar.Server.Constellation.Memory.ReadLog;
using Bazaar.Server.Constellation.MemoryLoop;
using Bazaar.Server.Constellation.MemoryTools;
using Bazaar.Server.Constitution.Postgres;
using Bazaar.Server.Council.Hosting;
using Bazaar.Server.Council.Postgres;
using Bazaar.Server.CredentialBroker.Postgres;
using Bazaar.Server.CredentialBroker.Rotation.Postgres;
using Bazaar.Server.CredentialBroker.Wag.Postgres;
using Bazaar.Server.DeviceEnrolment.Postgres;
using Bazaar.Server.DevSandbox;
using Bazaar.Server.DevSandbox.Linux;
using Bazaar.Server.DevSandbox.Wasm.Wasmtime;
using Bazaar.Server.DevSandbox.Windows;
using Bazaar.Server.Diagnostics;
using Bazaar.Server.Diagnostics.Adapters;
using Bazaar.Server.Diagnostics.Postgres;
using Bazaar.Server.Embeddings.Postgres;
using Bazaar.Server.Engines.Postgres;
using Bazaar.Server.Gateway.Adapters.Anthropic;
using Bazaar.Server.Gateway.Adapters.Gemini;
using Bazaar.Server.Gateway.Adapters.OpenAi;
using Bazaar.Server.Gateway.AnthropicDirect;
using Bazaar.Server.Gateway.Catalogue.Postgres;
using Bazaar.Server.Gateway.FreeLlmApi;
using Bazaar.Server.Gateway.LocalRuntime;
using Bazaar.Server.Gateway.Seeding;
using Bazaar.Server.Gc.Body;
using Bazaar.Server.Gc.Postgres;
using Bazaar.Server.Gc.Skimmer;
using Bazaar.Server.Gc.Skimmer.Postgres;
using Bazaar.Server.GcMetadata.Postgres;
using Bazaar.Server.GcReactions.Postgres;
using Bazaar.Server.GeneticMemory;
using Bazaar.Server.GeneticMemory.Postgres;
using Bazaar.Server.Git;
using Bazaar.Server.Git.GitLab;
using Bazaar.Server.GitHub.Auth;
using Bazaar.Server.GitHub.Postgres;
using Bazaar.Server.Health.Postgres;
using Bazaar.Server.Hive.Approvals;
using Bazaar.Server.Hive.Postgres;
using Bazaar.Server.Host.Startup;
using Bazaar.Server.Hosting;
using Bazaar.Server.Http;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Kek.Postgres;
using Bazaar.Server.Identity.Postgres;
using Bazaar.Server.Interrupts.Postgres;
using Bazaar.Server.IssueFiler.Postgres;
using Bazaar.Server.Kodo.Postgres;
using Bazaar.Server.Mail.BuiltIn;
using Bazaar.Server.Mail.BuiltIn.Identity;
using Bazaar.Server.Mail.BuiltIn.Identity.Postgres;
using Bazaar.Server.Mail.Cloudflare;
using Bazaar.Server.Mail.Generic;
using Bazaar.Server.Mail.MimeKit;
using Bazaar.Server.Mail.Postgres;
using Bazaar.Server.Mail.ScamBait;
using Bazaar.Server.MemberRoster.Postgres;
using Bazaar.Server.Mentions.Postgres;
using Bazaar.Server.Mirror.Postgres;
using Bazaar.Server.Modules.Postgres;
using Bazaar.Server.Narrative.Postgres;
using Bazaar.Server.Notifications.Postgres;
using Bazaar.Server.OfflineSync;
using Bazaar.Server.Org.Postgres;
using Bazaar.Server.Portability;
using Bazaar.Server.Portability.Postgres;
using Bazaar.Server.Portability.Sandbox;
using Bazaar.Server.Presence.Postgres;
using Bazaar.Server.Projects.Postgres;
using Bazaar.Server.Quarantine.Postgres;
using Bazaar.Server.ReaderSessions.Postgres;
using Bazaar.Server.Reimport.Postgres;
using Bazaar.Server.Retention.Gateway.Postgres;
using Bazaar.Server.Sanitization;
using Bazaar.Server.SealedStorage;
using Bazaar.Server.Security;
using Bazaar.Server.Security.Credentials;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Setup.Probes.Postgres;
using Bazaar.Server.SignIn.Postgres;
using Bazaar.Server.SignIn.WebAuthn;
using Bazaar.Server.SignIn.WebAuthn.Registration;
using Bazaar.Server.SignIn.WebAuthn.Session;
using Bazaar.Server.Skimmer.Postgres;
using Bazaar.Server.Souls.Postgres.Retirement;
using Bazaar.Server.Souls.Retirement;
using Bazaar.Server.StatusProviders;
using Bazaar.Server.TalentPool.Postgres;
using Bazaar.Server.ThinkingGc.Postgres;
using Bazaar.Server.TimeMachine.Postgres;
using Bazaar.Server.Twin.Postgres;
using Bazaar.Server.Vault.Postgres;
using Bazaar.Server.VmDensity;
using Bazaar.Server.VmDensity.Abstractions;
using Bazaar.Server.VmDisplay.AgentTools;
using Bazaar.Server.Vms.Lifecycle;
using Bazaar.Server.Vms.Postgres;
using Bazaar.Server.Walkthrough.Postgres;
using Bazaar.Server.Wire.Connection;
using Bazaar.Vault.Http;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Jobs;
using Cdax.Jobs.DependencyInjection;
using Cdax.Jobs.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// The whole server service graph, in the order the host runs it. <c>Program.cs</c> calls this once; a test calls it to prove the
/// graph resolves, so a missing registration fails in CI instead of at the first start.
/// </summary>
public static class HostApplicationExtensions
{
    /// <summary>Registers every host module. Does not add the Windows service or systemd hooks, nor the status listener.</summary>
    public static IServiceCollection AddBazaarHostApplication(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddBazaarDevAuth(configuration);
        services.AddBazaarSignInHostEnrolment();
        services.AddBazaarHostOptions(configuration);
        services.AddKekHostOptions(configuration);
        services.AddBazaarHostRuntime(configuration);
        services.AddBazaarRecoveryHook(configuration);
        services.AddBazaarProviders();
        services.AddBazaarHostWire(configuration);
        services.AddBazaarHostWireDiscovery();
        services.AddBazaarHostInterrupts();
        services.AddBazaarHostConstitution();
        services.AddBazaarSync(configuration);
        services.AddBazaarGeneticMemoryReview();
        services.AddBazaarGeneticMemoryPostgres();
        services.AddBazaarIdentityKekPostgres();
        services.AddBazaarPostgresCredentialLeases();
        services.AddBazaarPostgresGitHubAppKeys();
        // The durable owner key registry and nonce store (doc 32 section 5a), registered before the modules that verify owner signatures.
        services.AddApprovalsPostgres();
        services.AddNotificationsPostgres();
        // The owner device enrolment stores and the durable publisher trust store (doc 32 section 5b, doc 48 section 1). Both are idempotent, and
        // the components of the same name call them too.
        services.AddBazaarDeviceEnrolmentPostgres();
        services.AddBazaarInstallPostgres();
        services.AddBazaarAgentsPostgres();
        services.AddBazaarGitHubPostgres();
        // The durable quarantine store (doc 15), bound before the coding harness ports so the fail-closed stand-in is not the one used.
        services.AddBazaarQuarantinePostgres();
        // The durable credential broker stores (doc 48 section 10, PROPOSED), bound before the broker module so its unavailable stand-ins are not the ones used.
        services.AddBazaarCredentialBrokerPostgres();
        services.AddBazaarColumnSealPostgres(configuration);
        services.TryAddSingleton<PersonKeyStore>();
        services.TryAddSingleton<ICrashKeyStore, PersonKeyStoreCrashKeys>();
        services.TryAddSingleton<Bazaar.Server.IssueFiler.Sinks.GitHub.IIssueGitHubTokenSource, IssueFilerGitHubTokenSource>();
        services.AddBazaarOwnerApprovalsPostgres();
        services.AddBazaarGateway();
        services.AddBazaarGatewayRetentionPostgres();
        services.AddBazaarSecretStore(configuration);
        // The host seams of the credential broker's rotation classes (doc 48 section 10, PROPOSED). After the secret store, whose re-wrap store they need; each seam is off until its operator setting is present.
        if (CdaxModuleRegistration.IsEnabled(configuration, CredentialBrokerRotationPostgresComponent.ManifestDefinition.Id))
        {
            services.AddBazaarCredentialBrokerRotationPostgres(configuration);
        }

        // The optional WAG grant detail store (doc 97, PROPOSED), bound before the WAG component so the fail-closed stand-in is not the one used. Off unless the module is enabled.
        if (CdaxModuleRegistration.IsEnabled(configuration, CredentialBrokerWagPostgresComponent.ManifestDefinition))
        {
            services.AddBazaarCredentialBrokerWagPostgres();
        }

        // The job queue is a Cdax module (Module.Jobs repository); its Bazaar component owns the Postgres store, the poller and the health contract (doc 82, doc 46 section 10).
        new Bazaar.Server.Jobs.JobsComponent().AddServices(services, configuration);
        services.AddBazaarPortabilityPostgres();
        // Doc 76: the durable stores of the optional re-import, offsite-sync and narrative modules. TryAdd, so they win over those modules' fail-closed or in-process defaults.
        services.AddBazaarReimportPostgres();
        services.AddBazaarArchiveSyncPostgres();
        services.AddBazaarNarrativePostgres();
        services.AddBazaarCatalogueStorePostgres();
        services.AddBazaarPresencePostgres();
        services.AddBazaarSignInPostgres();
        services.AddBazaarBackupPostgres();
        services.AddBazaarAdminSessionsPostgres();
        services.AddBazaarSignInWebAuthnPostgres();
        services.AddBazaarRolesPostgres();
        services.AddBazaarKodoPostgres();
        services.AddBazaarSkimmerPostgres();
        services.AddBazaarMirrorPostgres();
        services.AddBazaarEnginesPostgres();
        services.AddBazaarGcReactionsPostgres();
        services.AddBazaarConstitutionPostgres();
        // The RyuseiFuda stores (Kanban, schedule, roadmap) are one provider; compose it when any of the three components is enabled.
        if (CdaxModuleRegistration.IsEnabled(configuration, Bazaar.RyuseiFuda.Kanban.KanbanComponent.ManifestDefinition.Id)
            || CdaxModuleRegistration.IsEnabled(configuration, Bazaar.RyuseiFuda.Orrery.RyuseiScheduleComponent.ManifestDefinition.Id)
            || CdaxModuleRegistration.IsEnabled(configuration, Bazaar.RyuseiFuda.Roadmap.RoadmapComponent.ManifestDefinition.Id))
        {
            services.AddBazaarRyuseiFudaPostgres(configuration);
        }

        services.AddBazaarThinkingGcPostgres();
        // The gc component's Postgres side (log writer and reader, viewer rules, wire glue, agent post sink, provisioner). Skipped with the component.
        if (CdaxModuleRegistration.IsEnabled(configuration, Bazaar.Server.Gc.GcComponent.ManifestDefinition.Id))
        {
            services.AddBazaarGcPostgres();
        }
        services.AddBazaarGcMetadataPostgres();
        services.AddBazaarVaultPostgres();
        services.AddBazaarSetupProbesPostgres();
        // The gc-skimmer component is off by default; its consumers (and the archive bridge they read texts through) are registered only when it is on.
        if (CdaxModuleRegistration.IsEnabled(configuration, GcSkimmerComponent.ManifestDefinition))
        {
            services.AddBazaarGcSkimmerPostgres();
        }
        services.AddBazaarCalendarPostgres();
        services.AddBazaarInterruptsPostgres();
        services.AddBazaarMentionsPostgres();
        services.AddBazaarAuditReaderPostgres();
        // The audit sinks' cursor store and chain reader (doc 40). No sink is enabled by default, so nothing dispatches from them yet.
        services.AddBazaarAuditSinksPostgres();
        // The audit viewer's read port over audit_log (doc 40, doc 48 section 5.4). The viewer itself is the audit-view component.
        services.AddBazaarAuditViewPostgres();
        services.AddBazaarReaderSessionsPostgres();
        services.AddBazaarCompanyMemoryPostgres();
        services.AddBazaarTwinPostgres();
        services.AddBazaarOrgPostgres();
        services.AddBazaarWalkthroughPostgres();
        services.AddBazaarMemberRosterPostgres();
        services.AddBazaarTimeMachinePostgres();
        services.AddBazaarHivePostgres();
        services.AddBazaarTalentPoolPostgres();
        Bazaar.Skills.Postgres.SkillsPostgresServiceCollectionExtensions.AddBazaarSkillsPostgres(services);
        services.AddProjectsPostgres();
        services.AddBazaarAccountApprovalPostgres();
        services.AddBazaarLegalHoldReaderPostgres();
        // The built-in person key eraser for the erasure coordinator, which the erasure component registers (doc 01 C01).
        services.AddBazaarErasurePostgres();
        services.AddBazaarStatusProvidersPostgres();
        // The durable stores of the hardware probe, the resource ledger, the watchdog and sleep/wake (docs 74 and 75). Each is registered only when its
        // provider component is on, so a host that leaves them off keeps the process-local stores and no ledger (the ledger then fails closed).
        if (CdaxModuleRegistration.IsEnabled(configuration, Bazaar.Server.HardwareProbe.Postgres.HardwareProbePostgresComponent.ManifestDefinition))
        {
            Bazaar.Server.HardwareProbe.Postgres.HardwareProbePostgresServiceCollectionExtensions.AddBazaarHardwareProbePostgres(services);
        }

        if (CdaxModuleRegistration.IsEnabled(configuration, Bazaar.Server.ResourceLedger.Postgres.ResourceLedgerPostgresComponent.ManifestDefinition))
        {
            Bazaar.Server.ResourceLedger.Postgres.ResourceLedgerPostgresServiceCollectionExtensions.AddBazaarResourceLedgerPostgres(services);
        }

        if (CdaxModuleRegistration.IsEnabled(configuration, Bazaar.Server.Watchdog.Postgres.WatchdogPostgresComponent.ManifestDefinition))
        {
            Bazaar.Server.Watchdog.Postgres.WatchdogPostgresServiceCollectionExtensions.AddBazaarWatchdogPostgres(services);
        }

        if (CdaxModuleRegistration.IsEnabled(configuration, Bazaar.Server.SleepWake.Postgres.SleepWakePostgresComponent.ManifestDefinition))
        {
            Bazaar.Server.SleepWake.Postgres.SleepWakePostgresServiceCollectionExtensions.AddBazaarSleepWakePostgres(services);
        }

        // The sealed-storage components (doc 61) need an audit sink from the host; there is no silent default.
        services.TryAddSingleton<ISealAuditSink, HostSealAuditSink>();
        // Coding harness (doc 17). Off unless Coding:Harness:Enabled is true. When on, the ports with no production source yet
        // (repo directory, work-share layout, worktree allocator, git identity, parent-turn directory, agent state, push session
        // records) must be bound, or the host fails at start naming the port.
        services.AddBazaarAgentStatePorts(configuration);
        services.AddBazaarCodingHarness(configuration);
        // The forge providers (doc 52) and everything that calls them (events poller, PR wire handlers, agent tools, community bridge)
        // lease through one credential source, so it is bound whether or not the harness is on. It maps a repository to its GitHub
        // installation through IGitRepositoryDirectory, and refuses any other forge with a typed error, so no request reaches a forge
        // without a credential. TryAdd: the harness's registration above is the same source.
        services.AddBazaarGitHubCredentialSource();
        services.AddBazaarGitLabCredentialSource();
        services.AddBazaarScreenToolPolicy();

        // The Psych Ward (always composed) and Lucky depend on the sanitizer abstractions only
        // (Bazaar.Server.Sanitization.Abstractions). The host supplies the one implementation.
        services.TryAddSingleton<ITextSanitizer, TextSanitizer>();

        // Lucky runs (docs/design/26-fun-systems.md, section 6): the Postgres provider supplies the stores and the run sink; the Kanban
        // bridge supplies the card writer, which degrades to no cards when the Kanban task service is not bound.
        if (CdaxModuleRegistration.IsEnabled(configuration, Bazaar.Lucky.LuckyComponent.ManifestDefinition.Id))
        {
            services.AddBazaarLuckyPostgres();
            services.AddBazaarLuckyKanban();
        }

        // The density governor's host memory port (doc 59 section 8). The governor still admits every start until the host also
        // supplies the VM directory and VM control ports, which have no implementation yet.
        if (CdaxModuleRegistration.IsEnabled(configuration, VmDensityComponent.ManifestDefinition.Id)
            && (OperatingSystem.IsLinux() || OperatingSystem.IsWindows()))
        {
            services.TryAddSingleton<IHostMemoryProbe>(_ => HostMemoryProbeSelection.CreateForCurrentOs());
        }

        // Bazaar Components (docs/design/BAZAAR-COMPONENTS.md). Each entry is one component; the kernel orders and validates them.
        // The GC component's hosted services (GC log, wire) start before the agent runtime that reads them.
        // The setup component shows its one-time bootstrap code through this; the setup modules themselves use no console.
        services.TryAddSingleton<Bazaar.Server.Setup.Host.IBootstrapCodeAnnouncer, ConsoleBootstrapCodeAnnouncer>();
        // The DM access flow reads gc.dm_access_approvers live from the settings store. Registered first, so the gc-metadata component keeps it.
        services.TryAddSingleton<Bazaar.Server.GcMetadata.IDmAccessOptionsSource, Bazaar.Server.GcMetadata.SettingsDmAccessOptionsSource>();
        services.AddCdaxModules(configuration, HostComponents.All);
        // After the components: the sign-in WebAuthn component replaces the passkey verifier, and the dev stand-in must win while dev auth is on.
        services.AddBazaarDevAuthPasskey(configuration);
        // Health's Postgres stores replace the in-memory defaults that the Health component registered above.
        services.AddBazaarHealthPostgres();
        // The Embeddings component's Postgres stores (profile and index). Registered with TryAdd, so the component needs no default for them.
        services.AddBazaarEmbeddingsPostgres();
        services.AddBazaarEmbeddingsHost(configuration);
        services.AddBazaarGcForkTarget();

        // The memory graph (Bazaar.Server.Constellation) is wired here, not in a component: the Constellation component cannot
        // reference its own module project, and the graph sink depends on the Memory module. Only when Constellation is enabled.
        if (CdaxModuleRegistration.IsEnabled(configuration, ConstellationComponent.ManifestDefinition.Id))
        {
            services.AddMemoryGraphProjection();

            // The memory loop (doc 08 section 7.1): an episode note at every turn end, consolidation queued when a drain completes, and the
            // shift-start recall armed. Wraps the final turn and availability sinks, so it comes before the turn-end flush that commits the note.
            if (CdaxModuleRegistration.IsEnabled(configuration, MemoryLoopComponent.ManifestDefinition.Id))
            {
                services.AddMemoryLoopSinks(configuration);
            }

            // An agent's queued memory writes are committed when its turn ends (doc 08 section 3). Wraps the final turn activity sink.
            services.AddMemoryTurnEndFlush();

            // The retrieval operation over the graph (constellation-memory-graph.md, "Retrieval operation"): memory.context.* settings,
            // vector seeds through the Vault query embedder when one is registered, the service and the memory.context wire command.
            Guid? constellationVault = Guid.TryParse(configuration[ConstellationComponent.VaultIdKey], out var constellationVaultId) ? constellationVaultId : null;
            services.AddMemoryContext(new MemoryContextHostOptions(constellationVault));

            // The durable owner-read log (constellation/0003): owner reads of another agent's memory are recorded and hash-chained,
            // and a read that cannot be logged is refused.
            services.AddMemoryReadLog();
        }

        // The module manager's Postgres install store (modules/0001 and 0002). Registered before the module host wiring, which uses it.
        services.AddBazaarModuleManagerPostgres();
        // Puts each packaged module's approved permission set in force once the components are up (doc 48 section 1).
        services.AddBazaarModuleHostWiring(HostComponents.All.Select(c => c.Manifest));
        // Module selection, the rebuild queue and the catalogue snapshot the TUI reads (doc 37 section 4a, PROPOSED).
        services.AddBazaarModuleSelectionPostgres(HostComponents.All.Select(c => c.Manifest));
        services.AddBazaarBackupOffsite();
        // Mail provider back ends (doc 22): the MimeKit parser and encoder, then the back ends. The neutral mail component
        // registers the send ledger; each provider registers its own services here, so the core never names a provider.
        services.AddBazaarMailMimeKit();
        services.AddBazaarMailGeneric();
        services.AddBazaarMailCloudflare();
        services.AddBazaarMailScamBait();
        // The built-in SMTP server (doc 22 WP9): listeners start only when mail.backend is builtin_server, with a TLS certificate.
        // Both ride their components' Enabled values: a disabled component leaves no listener host and no mailbox store behind.
        if (CdaxModuleRegistration.IsEnabled(configuration, Bazaar.Server.Mail.BuiltIn.MailBuiltInComponent.ManifestDefinition))
        {
            services.AddBazaarMailBuiltIn();
        }

        if (CdaxModuleRegistration.IsEnabled(configuration, Bazaar.Server.Mail.BuiltIn.MailBuiltInPostgresComponent.ManifestDefinition))
        {
            services.AddBazaarMailBuiltInPostgres();
        }

        // The Identity-side mailbox app credentials (doc 22 WP9, "Mailbox auth port"): replace the deny-all submission login. Without this
        // component the built-in server still loads and receives; every submission login is refused.
        if (CdaxModuleRegistration.IsEnabled(configuration, Bazaar.Server.Mail.BuiltIn.Identity.MailBuiltInIdentityComponent.ManifestDefinition))
        {
            Bazaar.Server.Mail.BuiltIn.Identity.MailBuiltInIdentityServiceCollectionExtensions.AddBazaarMailBuiltInIdentity(services);
            Bazaar.Server.Mail.BuiltIn.Identity.Postgres.MailBuiltInIdentityPostgresServiceCollectionExtensions.AddBazaarMailBuiltInIdentityPostgres(services);
        }
        // Inbound delivery and submission for the built-in server (doc 22 WP4 and WP6, PROPOSED): replaces the deferring sinks that answer 451.
        // Not default-installed: an operator enables mail-delivery (and mail-delivery-postgres for the store) to turn it on.
        if (CdaxModuleRegistration.IsEnabled(configuration, Bazaar.Server.Mail.Delivery.MailDeliveryComponent.ManifestDefinition))
        {
            Bazaar.Server.Mail.Delivery.MailDeliveryServiceCollectionExtensions.AddBazaarMailDelivery(services);
        }

        if (CdaxModuleRegistration.IsEnabled(configuration, Bazaar.Server.Mail.Delivery.Postgres.MailDeliveryPostgresComponent.ManifestDefinition))
        {
            Bazaar.Server.Mail.Delivery.Postgres.MailDeliveryPostgresServiceCollectionExtensions.AddBazaarMailDeliveryPostgres(services);
        }

        services.AddBazaarMailPostgres();
        // The community Postgres stores: policy source, log reader, draft store, action SQL (doc 36 WP7 and WP8).
        services.AddBazaarCommunityPostgres();
        // The community draft seams: GitHub adapter and its bridge, owner keys, action store (doc 36 WP7 and WP8).
        services.AddBazaarCommunityHost();
        // The Council's Vault decision writer (C24). It resolves the Vault writer on first use.
        services.AddBazaarCouncilDecisionVault();
        services.AddBazaarCouncilHostAdapters();
        // The Council's Postgres store and health sources (the Council component itself carries no database code).
        services.AddBazaarCouncilPostgres();
        services.AddBazaarCouncilSettings();
        FreeLlmApiComponent.RequireComponentWhenGatewayIsOn(configuration);
        AnthropicDirectComponent.RequireComponentWhenGatewayIsOn(configuration);
        LocalRuntimeComponent.RequireComponentWhenGatewayIsOn(configuration);
        // The dev policy seed's agent list (dev only). Bound here because the gateway composition has no configuration.
        services.AddOptions<DevAgentSeedOptions>()
            .Bind(configuration.GetSection(DevAgentSeedOptions.SectionName))
            .Validate(options => options.Agents.TrueForAll(agent => agent.AgentId != Guid.Empty), "A dev agent needs an agent id.")
            .ValidateOnStart();
        // Pairing and refresh services (doc 32). Their routes are mapped by MapBazaarSignIn in Program.cs.
        services.AddBazaarRemoteAuth(configuration);
        services.AddBazaarBlobsPostgres();
        services.AddBazaarBlobFileSystem(configuration);
        services.AddBazaarBlobHttp(configuration);
        services.AddBazaarSearchHttp(configuration);
        services.AddBazaarVaultHttp(configuration);
        services.TryAddSingleton<IOfflineSyncRequestAuthenticator, HostOfflineSyncAuthenticator>();
        services.AddBazaarCompanyReadOptions();
        services.AddBazaarArchive();
        services.AddVolatileStoreGuard();
        return services;
    }
}
