using Bazaar.Server.AccountApproval.Postgres;
using Bazaar.Server.Agents.Postgres;
using Bazaar.Server.Calendar.Postgres;
using Bazaar.Server.CodingStore.Postgres;
using Bazaar.Server.Company;
using Bazaar.Server.Company.Postgres;
using Bazaar.Server.CompanyBuild.Postgres;
using Bazaar.Server.CompanyMemory.Postgres;
using Bazaar.Server.Constellation.Memory;
using Bazaar.Server.Constitution.Postgres;
using Bazaar.Server.Council.Data;
using Bazaar.Server.Data.Migrations;
using Bazaar.Server.DeviceEnrolment.Postgres;
using Bazaar.Server.Diagnostics.Postgres;
using Bazaar.Server.Gateway.Postgres;
using Bazaar.Server.GcReactions.Postgres;
using Bazaar.Server.GeneticMemory.Postgres;
using Bazaar.Server.Health.Postgres;
using Bazaar.Server.Hive.Postgres;
using Bazaar.Server.Kodo.Postgres;
using Bazaar.Server.Mail;
using Bazaar.Server.Mirror.Postgres;
using Bazaar.Server.Modules.Persistence;
using Bazaar.Server.OfflineSync.Postgres;
using Bazaar.Server.Portability.Postgres;
using Bazaar.Server.Presence.Postgres;
using Bazaar.Server.Projects;
using Bazaar.Server.PsychWard.Postgres;
using Bazaar.Server.Setup.FirstRun.Postgres;
using Bazaar.Server.Setup.Postgres;
using Bazaar.Server.SignIn.Postgres;
using Bazaar.Server.TalentPool.Postgres;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Walkthrough.Postgres;
using Cdax.Database;
using Cdax.Setup;

namespace Bazaar.Server.Host.Startup;

/// <summary>The migration files the host runs: the server's own, the module manager's <c>modules</c> namespace, the Gateway module's <c>gateway</c> namespace, and the module component files under Sql/components/ (Vms, Council, Hive, Talent Pool, Account Approval, Setup, Setup first-run, Company, Agents, Calendar, Constellation, Health, GitHub, Lucky, and the rest), plus the portability namespace (import jobs, doc 44) from the Portability.Postgres assembly.</summary>
public static class HostMigrations
{
    /// <summary>Every module's migrations, read from their assemblies.</summary>
    public static IMigrationSource Source() => new CompositeMigrationSource(
        new EmbeddedMigrationSource(typeof(Bazaar.Server.Sql.SqlAssembly).Assembly),
        new EmbeddedMigrationSource(typeof(ModuleManagerRepository).Assembly),
        new EmbeddedMigrationSource(typeof(UsageRepository).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.Gateway.Catalogue.Postgres.PostgresPriceTableStore).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.Observatory.Postgres.PostgresUsageHourStore).Assembly),
        new ComponentMigrationSource(typeof(EnvironmentRepository).Assembly),
        new ComponentMigrationSource(typeof(CouncilStore).Assembly),
        new ComponentMigrationSource(typeof(PgHiveGrantStore).Assembly),
        new ComponentMigrationSource(typeof(TalentPoolPostgresManifest).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Skills.Postgres.SkillsPostgresManifest).Assembly),
        new ComponentMigrationSource(typeof(PostgresApplyResultStore).Assembly),
        new EmbeddedMigrationSource(typeof(PostgresImportJobStore).Assembly),
        new EmbeddedMigrationSource(typeof(Bazaar.Server.Rollout.Postgres.PgRolloutStore).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.VmEgress.Postgres.PostgresEgressAllowlistStore).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.Notifications.Postgres.PostgresReceiptStore).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Install.Postgres.PostgresTrustedKeyStore).Assembly),
        new EmbeddedMigrationSource(typeof(Bazaar.Server.ExportFramework.ExportFrameworkComponent).Assembly),
        new EmbeddedMigrationSource(typeof(Bazaar.Server.Narrative.NarrativeComponent).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.SignIn.WebAuthn.Credentials.PostgresPasskeyCredentialStore).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.TimeMachine.Postgres.PostgresForkLinkStore).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.Playtest.Postgres.PostgresPlaytestRunStore).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.WhatIf.Postgres.PostgresWhatIfRunStore).Assembly),
        new ComponentMigrationSource(typeof(PostgresEnrolmentStore).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.OwnerRecovery.Postgres.PostgresRecoveryCaseStore).Assembly),
        new ComponentMigrationSource(typeof(PgWardStayStore).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.VmMounts.Postgres.PostgresCanaryStore).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.VmGuestNonce.Postgres.PostgresGuestNonceStore).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.VmEnvironment.Postgres.PostgresEnvironmentWaitlistStore).Assembly),
        new ComponentMigrationSource(typeof(PgGmtLedger).Assembly),
        new ComponentMigrationSource(typeof(PgProjectStore).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.StatusIncidents.StatusIncidentsComponent).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.AuditAnomaly.AuditAnomalyComponent).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.Support.SupportComponent).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.ReaderSessions.Postgres.PostgresHandoverStore).Assembly),
        new ComponentMigrationSource(typeof(PgMetricStore).Assembly),
        new ComponentMigrationSource(typeof(PgDecisionLinkIndex).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.Twin.Postgres.PgTwinFactStore).Assembly),
        new ComponentMigrationSource(typeof(PostgresMirrorStore).Assembly),
        new ComponentMigrationSource(typeof(MailComponent).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.Mail.BuiltIn.Identity.Postgres.PgMailboxCredentialStore).Assembly),
        new ComponentMigrationSource(typeof(PgGcReactionStore).Assembly),
        new ComponentMigrationSource(typeof(PgConstitutionAckStore).Assembly),
        new ComponentMigrationSource(typeof(PostgresAccountApprovalStore).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.Council.SiteAccess.Postgres.PostgresSiteTriageStore).Assembly),
        new ComponentMigrationSource(typeof(PostgresCompanyProfileStore).Assembly),
        new ComponentMigrationSource(typeof(PostgresFirstRunStore).Assembly),
        new ComponentMigrationSource(typeof(PostgresToolCallStore).Assembly),
        new ComponentMigrationSource(typeof(PgAgentFirstRunSeeds).Assembly),
        new EmbeddedMigrationSource(typeof(PgPresenceStore).Assembly),
        new EmbeddedMigrationSource(typeof(Bazaar.Server.WorkLife.Postgres.PgAgentScheduleSource).Assembly),
        new EmbeddedMigrationSource(typeof(Bazaar.Server.Engines.Postgres.Grants.EngineGrantStore).Assembly),
        new EmbeddedMigrationSource(typeof(PostgresHandoffCodeStore).Assembly),
        new EmbeddedMigrationSource(typeof(Bazaar.Server.Components.Backup.Postgres.PostgresBackupRunLog).Assembly),
        new EmbeddedMigrationSource(typeof(PostgresModuleSelection).Assembly),
        new EmbeddedMigrationSource(typeof(PgKodoJournalStore).Assembly),
        new EmbeddedMigrationSource(typeof(Bazaar.Server.Kodo.Incidents.Postgres.PgIncidentStore).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.GitHub.Postgres.GitHubPostgresRegistration).Assembly),
        new ComponentMigrationSource(typeof(CalendarRepository).Assembly),
        new ComponentMigrationSource(typeof(PostgresWalkthroughPrefsStore).Assembly),
        new ComponentMigrationSource(typeof(PgMemoryGraphStore).Assembly),
        new ComponentMigrationSource(OfflineSyncPostgresServiceCollectionExtensions.MigrationAssembly),
        new ComponentMigrationSource(typeof(Bazaar.Lucky.LuckyComponent).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.AuditSinks.Postgres.AuditSinksPostgresComponent).Assembly),
        // Modules added after the first host list (docs 70, 76): their embedded SQL was never applied by `bazaar migrate`.
        new EmbeddedMigrationSource(typeof(Bazaar.Server.IssueFiler.Postgres.PostgresIssueLedger).Assembly),
        new EmbeddedMigrationSource(typeof(Bazaar.Server.Reimport.ReimportComponent).Assembly),
        new EmbeddedMigrationSource(typeof(Bazaar.Server.ArchiveSync.ArchiveSyncComponent).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.Quarantine.Postgres.QuarantinePostgresComponent).Assembly),
        new EmbeddedMigrationSource(typeof(PostgresCrashStore).Assembly),
        new EmbeddedMigrationSource(typeof(Bazaar.Server.Souls.Postgres.PostgresSoulBindings).Assembly),
        new EmbeddedMigrationSource(typeof(Bazaar.Server.ColumnSeal.Postgres.PostgresColumnDekStore).Assembly),
        // Doc 74 and doc 75 modules and their Postgres providers: the probe and the ledger keep their files under Sql/components, the watchdog and
        // sleep/wake under Data/Sql. The providers add no files of their own except the ledger's TTL table.
        new ComponentMigrationSource(typeof(Bazaar.Server.HardwareProbe.HardwareProbeComponent).Assembly),
        new ComponentMigrationSource(typeof(Bazaar.Server.ResourceLedger.ResourceLedgerComponent).Assembly),
        new EmbeddedMigrationSource(typeof(Bazaar.Server.ResourceLedger.Postgres.PostgresResourceLedger).Assembly),
        new EmbeddedMigrationSource(typeof(Bazaar.Server.Watchdog.WatchdogComponent).Assembly),
        new EmbeddedMigrationSource(typeof(Bazaar.Server.SleepWake.SleepWakeComponent).Assembly),
        // Doc 48 section 10: the credential broker's tables (grants, revocations, rotation state and staged candidates) under Sql/components/credential_broker.
        new ComponentMigrationSource(typeof(Bazaar.Server.CredentialBroker.Postgres.PostgresRotationCandidateLog).Assembly),
        // Doc 97 and doc 48 section 10 "Grant shape": the optional WAG grant detail table under Sql/components/credential_broker_wag_postgres (created even while the module is off; it holds nothing until a WAG grant is written).
        new ComponentMigrationSource(typeof(Bazaar.Server.CredentialBroker.Wag.Postgres.PostgresWagGrantStore).Assembly),
        // Doc 48 section 12: data-subject requests (dsr_request) under Sql/compliance.
        new EmbeddedMigrationSource(typeof(Bazaar.Server.Compliance.Postgres.PostgresDsrStore).Assembly),
        // Doc 48 section 12: one privacy_settings row per instance (the instance id) under Sql/instance_identity.
        new EmbeddedMigrationSource(typeof(Bazaar.Server.InstanceIdentity.Postgres.PostgresInstanceId).Assembly));
}
