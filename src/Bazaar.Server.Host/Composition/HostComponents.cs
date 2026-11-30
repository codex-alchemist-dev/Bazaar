using Bazaar.Distribution;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// Every Bazaar Component this host ships (docs/design/BAZAAR-COMPONENTS.md, "Distribution manifests"). The list is data: the embedded
/// <c>distribution.json</c> names each component's assembly and type, and <see cref="DistributionLoader"/> builds them in that order. The
/// host holds no C# list of features. The service graph registers the components and the migration runner orders their SQL namespaces from
/// the same list, so the two never disagree about which components exist. A component limited to an operating system stays in the list
/// everywhere, so the graph, the migration order and the module manager still see it, and registers nothing off its system.
/// </summary>
public static class HostComponents
{
<<<<<<< HEAD
    public static IReadOnlyList<ICdaxModule> All { get; } =
    [
        new AuditComponent(),
        new Bazaar.Server.Security.SecurityComponent(),
        new ReadAuditComponent(),
        new Bazaar.Server.ReadAudit.Npgsql.ReadAuditNpgsqlComponent(),
        new Bazaar.Server.ProgramLogs.ProgramLogsComponent(),
        new SettingsComponent(),
        new SetupComponent(),
        new WalkthroughComponent(),
        new SoulProfileComponent(),
        new FirstRunAdaptersComponent(),
        new RetentionComponent(),
        new Bazaar.Erasure.ErasureComponent(),
        new ObservatoryComponent(),
        new ObservatoryPostgresComponent(),
        new ArchiveComponent(),
        new SkimmerComponent(),
        new GcSkimmerComponent(),
        new MirrorComponent(),
        new GatewayRetentionComponent(),
        new CatalogueComponent(),
        new KekComponent(),
        new KekCustodyAuditComponent(),
        new Bazaar.Server.Identity.IdentityComponent(),
        new Bazaar.Server.Identity.Kek.DpapiKekComponent(),
        new Bazaar.Server.Identity.Kek.Tpm.TpmKekComponent(),
        new Bazaar.Secrets.Keyring.KeyringKekComponent(),
        new OpenBaoKekComponent(),
        new GcComponent(),
        new GcMetadataComponent(),
        new ThinkingGcComponent(),
        new GcReactionsComponent(),
        new CalendarComponent(),
        new InterruptsComponent(),
        new GcDigestComponent(),
        new HandoverInboxComponent(),
        new OrgComponent(),
        new Bazaar.Server.Company.CompanyComponent(),
        new CompanyBuildComponent(),
        new CodingWorkspaceGitHubComponent(),
        // Server-side PR verification (doc 17). Runs nothing until a confined command runner is supplied or Bazaar:Verification:AllowUnconfinedRunner is set.
        new Bazaar.Server.Verification.VerificationComponent(),
        new Bazaar.Server.Company.Postgres.CompanyPostgresComponent(),
        new FunComponent(),
        new LuckyComponent(),
        new KanbanComponent(),
        new RyuseiScheduleComponent(),
        new RoadmapComponent(),
        new CommunityComponent(),
        new RolesComponent(),
        new SignInComponent(),
        new SignInWebAuthnComponent(),
        new WebAdminComponent(),
        new AuditReaderComponent(),
        new CommunityGitHubComponent(),
        new CommunityGitHubBridgeComponent(),
        new MemberRosterComponent(),
        new StatusProvidersComponent(),
        new ConstellationComponent(),
        new Bazaar.Server.GitSolarSystem.GitSolarSystemComponent(),
        new LibGit2HistoryComponent(),
        new Bazaar.Server.Constellation.GraphRetrieval.GraphRetrievalCpuComponent(),
        new BackupComponent(),
        new SearchComponent(),
        new PgFtsSearchComponent(),
        // Backup provider modules (doc 33, "Provider modules [PROPOSED]"): offsite targets and the base-backup engine.
        new ResticBackupComponent(),
        new DirectoryBackupComponent(),
        new PgBasebackupComponent(),
        new BackupHttpComponent(),
        new HttpRateLimitingComponent(),
        new Bazaar.Resilience.ResilienceComponent(),
        new VaultComponent(),
        new VaultGitComponent(),
        new LibGit2RemoteComponent(),
        // Forge composition (doc 52, "Forges"): the neutral Git module (forge registry, merge gate, read service), then the GitHub and
        // GitLab providers. Both providers depend on "git", so the kernel starts the module first.
        new Bazaar.Server.Git.GitServerComponent(),
        new Bazaar.Server.Git.GitHub.GitHubComponent(),
        new Bazaar.Server.Git.GitLab.GitLabComponent(),
        new MentionsComponent(),
        new TimeMachineComponent(),
        // What If and Playtest (docs/design/26 sections 3 and 7). Their ports with no production binding fail closed at resolve time (docs/FEATURES.md).
        new WhatIfComponent(),
        new WhatIfPostgresComponent(),
        new PlaytestComponent(),
        new PlaytestPostgresComponent(),
        new EmbeddingsComponent(),
        new EmbeddingsRemoteComponent(),
        new EmbeddingsGatewayComponent(),
        // Sealed storage (doc 61). The kernel orders them: sealed-storage, then sealed-git, then sealed-vault (after memory). sealed-vault
        // changes nothing unless Bazaar:SealedVault:Enabled is true.
        new SealedStorageComponent(),
        new Bazaar.Server.SealedStorage.Linux.SealedStorageLinuxComponent(),
        new Bazaar.Server.SealedStorage.Windows.SealedStorageWindowsComponent(),
        new SealedGitComponent(),
        new LinuxSealedGitComponent(),
        new WindowsSealedGitComponent(),
        new SealedVaultComponent(),
        // Sealed Passport and sealed bootstrap (doc 61 work packages 4 and 5), each with its OS providers. The OS providers register behind their own
        // platform guard. Passport sealing is a floor with no switch; plaintext profile folders stay refused unless the operator allows them.
        new SealedPassportComponent(),
        new Bazaar.Server.SealedPassport.Linux.SealedPassportLinuxComponent(),
        new Bazaar.Server.SealedPassport.Windows.SealedPassportWindowsComponent(),
        new SealedBootstrapComponent(),
        new Bazaar.Server.SealedBootstrap.SealedBootstrapLinuxComponent(),
        new Bazaar.Server.SealedBootstrap.SealedBootstrapWindowsComponent(),
        new HiveComponent(),
        new HiveApprovalsComponent(),
        new CompanyKnowledgeComponent(),
        new GeneticMemoryComponent(),
        new ProjectsComponent(),
        new HealthServerComponent(),
        new AnalyticsComponent(),
        new AnalyticsPostgresComponent(),
        new AnalyticsGitComponent(),
        new DashboardComponent(),
        new DashboardGcComponent(),
        new AccountApprovalComponent(),
        new OwnerQueueComponent(),
        // Provider manifests for the Postgres stores (kind Provider). The host still composes each store where it is needed.
        new RolesPostgresComponent(),
        new AccountApprovalPostgresComponent(),
        new DeviceEnrolmentPostgresComponent(),
        // Owner trust (doc 42 D9, doc 48 section 1): the owner approval verifier over the owner device key registry, the durable publisher key
        // trust store, and the biometric and device enrolment features that enrol the owner's keys. The first two replace the module host's
        // fail-closed fallbacks.
        new Bazaar.Install.OwnerApproval.InstallOwnerApprovalComponent(),
        new Bazaar.Install.Postgres.InstallPostgresComponent(),
        new Bazaar.Server.Biometric.BiometricComponent(),
        new Bazaar.Server.DeviceEnrolment.DeviceEnrolmentComponent(),
        new Bazaar.Server.DeviceEnrolment.Http.DeviceEnrolmentHttpComponent(),
        new IdentityPostgresComponent(),
        new SecretsPostgresComponent(),
        new SignInPostgresComponent(),
        new ApprovalsComponent(),
        new ApprovalsPostgresComponent(),
        new ApprovalsHttpComponent(),
        new CouncilComponent(),
        new ConstitutionComponent(),
        new CouncilHttpComponent(),
        new CouncilHostingComponent(),
        new CouncilAgentToolsComponent(),
        new CompanyMemoryComponent(),
        new TwinComponent(),
        new TalentPoolComponent(),
        new LoopGuardComponent(),
        new OutcomeLedgerComponent(),
        new OutcomeLedgerPostgresComponent(),
        new PortabilityPostgresComponent(),
        new ReputationComponent(),
        new ReputationPostgresComponent(),
        new ReviewLedgerComponent(),
        new ReviewLedgerPostgresComponent(),
        new AgentTurnsComponent(),
        new MailComponent(),
        new ReaderSessionsComponent(),
        new ModuleManagerComponent(),
        new Bazaar.Install.InstallComponent(),
        new Bazaar.ModulePermissions.ModulePermissionsComponent(),
        new Bazaar.ModulePermissions.Audit.ModulePermissionsAuditComponent(),
        new BackupPolicyComponent(),
        new MailPolicyComponent(),
        new MailDnsComponent(),
        new Bazaar.Server.Privacy.PrivacyComponent(),
        new ConduitComponent(),
        new WireDiscoveryComponent(),
        // Doc 90: every transport and codec is its own optional module; the connection layer offers whatever is installed.
        new Bazaar.Server.Transport.WebSocket.WebSocketTransportComponent(),
        new Bazaar.Server.Transport.Grpc.GrpcTransportComponent(),
        new Bazaar.Server.Transport.QuicNative.QuicTransportComponent(),
#pragma warning disable CA2252 // WebTransport is preview-gated in .NET 11 and ships off (doc 90 section 9).
        new Bazaar.Server.Transport.WebTransport.WebTransportComponent(),
#pragma warning restore CA2252
        new Bazaar.Server.Wire.Codecs.CborCodecComponent(),
        new Bazaar.Server.Wire.Codecs.MessagePackCodecComponent(),
        new Bazaar.Server.Wire.Codecs.MemoryPackCodecComponent(),
        new Bazaar.Server.Wire.Codecs.ProtobufCodecComponent(),
        new RemoteComponent(),
        new OfflineSyncComponent(),
        new Bazaar.Server.OfflineSync.Postgres.OfflineSyncPostgresComponent(),
        new GitHubComponent(),
        new OpenAiChatAdapterComponent(),
        new AnthropicMessagesAdapterComponent(),
        new GeminiGenerateContentAdapterComponent(),
        new FreeLlmApiComponent(),
        new AnthropicDirectComponent(),
        new Bazaar.Server.Providers.ClaudeCode.ClaudeCodeComponent(),
        new Bazaar.Server.Providers.ClaudeCode.Windows.ClaudeCodeWindowsComponent(),
        new ValkeyComponent(),
        new GarnetComponent(),
        new SystemPolicyComponent(),
        new DefaultRoutesComponent(),
        // The one host IRateLimiter, counted in the cache provider above and falling back to an in-process limiter (doc 15, PROPOSED). It
        // replaces the limiters other components register with TryAdd, so it wins whatever the order.
        new Bazaar.RateLimits.Cache.RateLimitsCacheComponent(),
        new KodoServerComponent(),
        new PresenceComponent(),
        new Bazaar.Server.Engines.EnginesComponent(),
        new Bazaar.Server.EngineGcRecorder.EngineGcRecorderComponent(),
        new Bazaar.Server.EngineRelay.EngineRelayComponent(),
        new Bazaar.Server.EngineTool.EngineToolComponent(),
        new Bazaar.Server.Presence.Sources.PresenceSourcesComponent(),
        new Bazaar.Server.WorkLife.Scheduler.WorkLifeSchedulerComponent(),
        new Bazaar.Server.WorkLife.Postgres.WorkLifePostgresComponent(),
        // Screenshot and input for agent VMs, the density governor and the shared browser pool (docs/design/59). Every port the host
        // does not supply yet keeps the module's own fail-closed default, so none of this does anything until the operator and the
        // missing host ports are in place. The pool's Linux host and image check register nothing off Linux, and Hyper-V answers
        // "not supported" off Windows; the KVM adapter is limited to Linux here.
        new VmDisplayComponent(),
        new VmDisplayGateComponent(),
        // The guest source's only adapter: IDisplayGuestExec over the channel directory. No channel is registered yet, so every guest call fails.
        new VmDisplayGuestChannelComponent(),
        new VmDisplayAuditComponent(),
        new VmDisplayAgentToolsComponent(),
        // Off unless Bazaar:VmDisplayAgentTargets:Enabled is true; until then it registers nothing and no screen tool is offered. It starts before
        // the tools component whatever its place in this list (the kernel orders by dependencies, then id).
        new VmAgentDisplayTargetsComponent(),
        new HyperVComponent(),
        new OsLimitedComponent(new KvmComponent(), OperatingSystem.IsLinux),
        new VmDensityComponent(),
        // Gives the governor its VM directory and control over the VM module. Every VM counts as busy until something can read exec, terminal
        // and browser activity, so it saves nothing; nothing in the host calls the governor yet either.
        new VmDensityVmsComponent(),
        // Baseline-zero B1. The DevSandbox components register their AddBazaar calls here (the host no longer calls them). The VM components carry
        // the manifest only; the VM backend switch is a follow-up.
        new DevSandboxComponent(),
        new DevSandboxLinuxComponent(),
        new DevSandboxWasmtimeComponent(),
        new DevSandboxWindowsComponent(),
        new VmDensityLinuxComponent(),
        new VmDensityWindowsComponent(),
        new VmEgressComponent(),
        new VmEgressApprovalsComponent(),
        new VmEgressApprovalsSecurityComponent(),
        new VmMountsProvidersComponent(),
        new VmTransportComponent(),
        new VmsComponent(),
        new VmsHyperVComponent(),
        new VmsKvmComponent(),
        new VmsWindowsSandboxComponent(),
        // Server terminals (doc 55, section 4; doc 16, C31): the broker, then the adapter that gives it the guest PTY channel. Without a VM
        // backend that provides the channel the broker keeps failing closed.
        new TerminalModule(),
        new TerminalVmsComponent(),
        new BrowserPoolComponent(),
        new BrowserPoolDisplayComponent(),
        new BrowserPoolLinuxHostComponent(),
        new BrowserPoolImageComponent(),
        new BrowserPoolGateComponent(),
        new BrowserPoolAuditComponent(),
        new BrowserPoolEgressComponent(),
        // Feature manifests for baseline zero (declared only; the host still registers these features' services itself).
        new Bazaar.Server.PsychWard.PsychWardComponent(),
        new Bazaar.Server.Sanitization.SanitizationComponent(),
        new Bazaar.Server.Souls.SoulsComponent(),
        new Bazaar.Server.Subagents.SubagentsComponent(),
        new Bazaar.Server.Wire.WireComponent(),
        // Baseline-zero B5: manifest-only components (docs/design/40); their services are added when the feature lands.
        new ArchiveGcComponent(),
        new ArchiveHttpComponent(),
        new SearchHttpComponent(),
        new AthanorVaultComponent(),
        new BlobsComponent(),
        new BlobsFileSystemComponent(),
        new BlobsHttpComponent(),
        new BlobsPostgresComponent(),
        new GatewayComponent(),
        new GatewayCataloguePostgresComponent(),
        new GatewaySelectionComponent(),
        new GcArchiveComponent(),
        new KodoPostgresComponent(),
        new MailCloudflareComponent(),
        new MailGenericComponent(),
        new MailMimeKitComponent(),
        new MailScamBaitComponent(),
        new ProvidersClaudeLaneComponent(),
        new SecretsComponent(),
        new ProvidersLinuxComponent(),
        new ProvidersWindowsComponent(),
        new VaultHttpComponent(),
    ];
=======
    /// <summary>The embedded resource name of this host's distribution manifest.</summary>
    public const string ManifestResource = "Bazaar.Server.Host.distribution.json";
>>>>>>> origin/main

    /// <summary>The components this host ships, in manifest order.</summary>
    public static IReadOnlyList<ICdaxModule> All { get; } = Load();

    private static List<ICdaxModule> Load()
    {
        var manifest = DistributionManifest.ReadEmbedded(typeof(HostComponents).Assembly, ManifestResource);
        return DistributionLoader.Load<ICdaxModule>(manifest)
            .Select(loaded => loaded.Applies ? loaded.Instance : new UnsupportedHereComponent(loaded.Instance))
            .ToList();
    }

    /// <summary>Keeps a component's manifest but registers none of its services, for a component whose platform is not this one.</summary>
    private sealed class UnsupportedHereComponent(ICdaxModule inner) : ICdaxModule
    {
        public ComponentManifest Manifest => inner.Manifest;

        public void AddServices(IServiceCollection services, IConfiguration configuration)
        {
        }
    }
}
