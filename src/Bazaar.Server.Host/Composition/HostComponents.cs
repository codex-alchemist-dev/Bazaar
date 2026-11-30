using Bazaar.Approvals;
using Bazaar.Approvals.Postgres;
using Bazaar.Archive;
using Bazaar.Archive.Gc;
using Bazaar.Archive.Http;
using Bazaar.Conduit;
using Bazaar.Http.RateLimiting;
using Bazaar.Lucky;
using Bazaar.Roles;
using Bazaar.Roles.Postgres;
using Bazaar.RyuseiFuda.Kanban;
using Bazaar.RyuseiFuda.Orrery;
using Bazaar.RyuseiFuda.Roadmap;
using Bazaar.Search;
using Bazaar.Search.Http;
using Bazaar.Search.PgFts;
using Bazaar.Server.AccountApproval;
using Bazaar.Server.AccountApproval.OwnerQueue;
using Bazaar.Server.AccountApproval.Postgres;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Analytics;
using Bazaar.Server.Analytics.Git;
using Bazaar.Server.Analytics.Postgres;
using Bazaar.Server.Dashboard;
using Bazaar.Server.Dashboard.Gc;
using Bazaar.Server.Approvals.Http;
using Bazaar.Server.Athanor.Vault;
using Bazaar.Server.AuditReader;
using Bazaar.Server.BackupPolicy;
using Bazaar.Server.Blobs;
using Bazaar.Server.Blobs.Http;
using Bazaar.Server.BrowserPool;
using Bazaar.Server.BrowserPool.Audit;
using Bazaar.Server.BrowserPool.Display;
using Bazaar.Server.BrowserPool.Egress;
using Bazaar.Server.BrowserPool.Gate;
using Bazaar.Server.BrowserPool.Image;
using Bazaar.Server.BrowserPool.Linux;
using Bazaar.Server.Calendar;
using Bazaar.Server.CodingWorkspace.GitHub;
using Bazaar.Server.Community;
using Bazaar.Server.Community.GitHub;
using Bazaar.Server.Community.GitHub.Bridge;
using Bazaar.Server.Company;
using Bazaar.Server.Company.Constitution;
using Bazaar.Server.CompanyBuild;
using Bazaar.Server.CompanyKnowledge;
using Bazaar.Server.CompanyMemory;
using Bazaar.Server.Components.Backup;
using Bazaar.Server.Components.Backup.DirectoryTarget;
using Bazaar.Server.Components.Backup.Http;
using Bazaar.Server.Components.Backup.PgBasebackup;
using Bazaar.Server.Components.Backup.Restic;
using Bazaar.Server.Components.Remote;
using Bazaar.Server.Constellation;
using Bazaar.Server.Council;
using Bazaar.Server.Council.AgentTools;
using Bazaar.Server.Council.Http;
using Bazaar.Server.Council.Hosting;
using Bazaar.Server.DeviceEnrolment.Postgres;
using Bazaar.Server.DevSandbox;
using Bazaar.Server.DevSandbox.Linux;
using Bazaar.Server.DevSandbox.Wasm.Wasmtime;
using Bazaar.Server.DevSandbox.Windows;
using Bazaar.Server.Embeddings;
using Bazaar.Server.Fun;
using Bazaar.Server.Garnet;
using Bazaar.Server.Gateway;
using Bazaar.Server.Gateway.Adapters.Anthropic;
using Bazaar.Server.Gateway.Adapters.Gemini;
using Bazaar.Server.Gateway.Adapters.OpenAi;
using Bazaar.Server.Gateway.AnthropicDirect;
using Bazaar.Server.Gateway.Catalogue;
using Bazaar.Server.Gateway.Catalogue.Postgres;
using Bazaar.Server.Gateway.FreeLlmApi;
using Bazaar.Server.Gateway.Selection;
using Bazaar.Server.Gateway.DefaultRoutes;
using Bazaar.Server.Gateway.SystemPolicy;
using Bazaar.Server.Gc;
using Bazaar.Server.Gc.Archive;
using Bazaar.Server.Gc.Skimmer;
using Bazaar.Server.GcMetadata;
using Bazaar.Server.GcReactions;
using Bazaar.Server.GeneticMemory;
using Bazaar.Server.Git.LibGit2;
using Bazaar.Server.GitHub;
using Bazaar.Server.Health;
using Bazaar.Server.Hive;
using Bazaar.Server.Hive.Approvals;
using Bazaar.Server.Host.Components.Audit;
using Bazaar.Server.Host.Components.ReadAudit;
using Bazaar.Server.Host.Components.Settings;
using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Kek.OpenBao;
using Bazaar.Server.Identity.Postgres;
using Bazaar.Server.GcDigest;
using Bazaar.Server.HandoverInbox;
using Bazaar.Server.Interrupts;
using Bazaar.Server.Kodo;
using Bazaar.Server.Kodo.Postgres;
using Bazaar.Server.LoopGuard;
using Bazaar.Server.Mail;
using Bazaar.Server.Mail.Cloudflare;
using Bazaar.Server.Mail.Generic;
using Bazaar.Server.Mail.MimeKit;
using Bazaar.Server.Mail.ScamBait;
using Bazaar.Server.MailDns;
using Bazaar.Server.MailPolicy;
using Bazaar.Server.MemberRoster;
using Bazaar.Server.Mentions;
using Bazaar.Server.Mirror;
using Bazaar.Server.ProgramLogs;
using Bazaar.Server.Modules;
using Bazaar.Server.Observatory;
using Bazaar.Server.Observatory.Postgres;
using Bazaar.Server.OfflineSync;
using Bazaar.Server.Org;
using Bazaar.Server.OutcomeLedger;
using Bazaar.Server.OutcomeLedger.Postgres;
using Bazaar.Server.Playtest;
using Bazaar.Server.Playtest.Postgres;
using Bazaar.Server.Portability.Postgres;
using Bazaar.Server.Presence;
using Bazaar.Server.Projects;
using Bazaar.Server.Providers.ClaudeLane;
using Bazaar.Server.Providers.Linux;
using Bazaar.Server.Providers.Windows;
using Bazaar.Server.ReaderSessions;
using Bazaar.Server.Reputation;
using Bazaar.Server.Reputation.Postgres;
using Bazaar.Server.Retention;
using Bazaar.Server.Retention.Gateway;
using Bazaar.Server.ReviewLedger;
using Bazaar.Server.ReviewLedger.Postgres;
using Bazaar.Server.SealedBootstrap;
using Bazaar.Server.SealedGit;
using Bazaar.Server.SealedGit.Linux;
using Bazaar.Server.SealedGit.Windows;
using Bazaar.Server.SealedPassport;
using Bazaar.Server.SealedStorage;
using Bazaar.Server.SealedVault;
using Bazaar.Server.Secrets;
using Bazaar.Server.Secrets.Postgres;
using Bazaar.Server.Setup.Host;
using Bazaar.Server.SignIn;
using Bazaar.Server.SignIn.Postgres;
using Bazaar.Server.SignIn.WebAuthn;
using Bazaar.Server.Skimmer;
using Bazaar.Server.SoulProfile;
using Bazaar.Server.StatusProviders;
using Bazaar.Server.TalentPool.Component;
using Bazaar.Server.Terminal;
using Bazaar.Server.Terminal.Vms;
using Bazaar.Server.Terminal.Wire;
using Bazaar.Server.ThinkingGc;
using Bazaar.Server.TimeMachine;
using Bazaar.Server.Twin;
using Bazaar.Server.Valkey;
using Bazaar.Server.Vault;
using Bazaar.Server.Vault.Git;
using Bazaar.Server.VmDensity;
using Bazaar.Server.VmDensity.Linux;
using Bazaar.Server.VmDensity.Vms;
using Bazaar.Server.VmDensity.Windows;
using Bazaar.Server.VmDisplay;
using Bazaar.Server.VmDisplay.AgentTools;
using Bazaar.Server.VmDisplay.AgentTools.Vms;
using Bazaar.Server.VmDisplay.Audit;
using Bazaar.Server.VmDisplay.Gate;
using Bazaar.Server.VmDisplay.GuestChannel;
using Bazaar.Server.VmDisplay.HyperV;
using Bazaar.Server.VmDisplay.Kvm;
using Bazaar.Server.VmEgress;
using Bazaar.Server.VmEgress.Approvals;
using Bazaar.Server.VmEgress.Approvals.Security;
using Bazaar.Server.VmMounts.Providers;
using Bazaar.Server.Vms;
using Bazaar.Server.Vms.HyperV;
using Bazaar.Server.Vms.Kvm;
using Bazaar.Server.Vms.WindowsSandbox;
using Bazaar.Server.VmTransport;
using Bazaar.Server.Walkthrough;
using Bazaar.Server.WebAdmin;
using Bazaar.Server.WhatIf;
using Bazaar.Server.WhatIf.Postgres;
using Bazaar.Server.Wire.Discovery;
using Bazaar.Vault.Http;
using Cdax.Core;
using Cdax.Core.Hosting;
using Cdax.Setup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// Every Bazaar Component this host ships (docs/design/BAZAAR-COMPONENTS.md). The service graph registers them and the migration
/// runner orders their SQL namespaces from the same list, so the two never disagree about which components exist.
/// </summary>
public static class HostComponents
{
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
        new ObservatoryBridgeComponent(),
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
        // The pane.frame handler and the owner-only pane: stream gate (doc 55, section 6.1), so clients can attach to server terminals.
        new TerminalWireComponent(),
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

    /// <summary>
    /// Registers a component only where its platform exists, for adapters that do not check the operating system themselves. The
    /// manifest is unchanged, so the graph, the migration order and the module manager still see the component everywhere.
    /// </summary>
    private sealed class OsLimitedComponent(ICdaxModule inner, Func<bool> supported) : ICdaxModule
    {
        public ComponentManifest Manifest => inner.Manifest;

        public void AddServices(IServiceCollection services, IConfiguration configuration)
        {
            if (supported())
            {
                inner.AddServices(services, configuration);
            }
        }
    }
}
