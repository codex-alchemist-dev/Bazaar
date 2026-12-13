using Bazaar.Server.Data.Migrations;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Cdax.Database;

namespace Bazaar.Server.Host.Tests;

public sealed class HostMigrationsTests
{
    [Fact]
    public void Composed_plan_includes_the_gateway_grants_migration()
    {
        // Plan is pure (no database), so this checks that the host's composed source discovers the gateway namespace.
        var plan = MigrationRunner.Plan(HostMigrations.Source(), BazaarMigrationNamespaces.Common, HostComponents.All.Select(c => c.Manifest));

        Assert.Contains(plan, f => f.Namespace == "gateway" && f.Version == 5 && f.Name == "gateway_grants");
    }

    [Theory]
    [InlineData("issue_filer")]
    [InlineData("reimport")]
    [InlineData("archive_sync")]
    public void Module_namespaces_added_with_docs_70_and_76_are_in_the_host_source(string migrationNamespace)
    {
        var source = HostMigrations.Source();

        Assert.Contains(migrationNamespace, source.Namespaces());
        Assert.NotEmpty(source.Load(migrationNamespace));
    }

    [Fact]
    public void The_rollout_release_table_is_in_the_host_source_so_the_rollout_driver_finds_it()
    {
        var source = HostMigrations.Source();

        Assert.Contains("rollout_postgres", source.Namespaces());
        Assert.Contains(source.Load("rollout_postgres"), f => f.Name == "release_record");
    }

    [Fact]
    public void Every_host_component_that_embeds_migrations_has_them_in_the_host_source()
    {
        // A module whose SQL ships in its assembly but is not listed in HostMigrations never gets its tables (the rollout store once failed this way).
        var known = HostMigrations.Source().Namespaces().ToHashSet(StringComparer.Ordinal);
        var pattern = new System.Text.RegularExpressions.Regex(@"\.Sql\.(?:components\.)?(?<ns>[^.]+)\.\d{4}_[^.]*\.sql$", System.Text.RegularExpressions.RegexOptions.CultureInvariant);
        var missing = HostComponents.All
            .Select(c => c.GetType().Assembly)
            .Distinct()
            .SelectMany(a => a.GetManifestResourceNames().Select(n => (Assembly: a.GetName().Name, Match: pattern.Match(n))))
            .Where(x => x.Match.Success && !known.Contains(x.Match.Groups["ns"].Value))
            .Select(x => x.Assembly + ": " + x.Match.Groups["ns"].Value)
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToList();

        Assert.True(missing.Count == 0, "Embedded migrations the host does not run:\n" + string.Join('\n', missing));
    }

    [Fact]
    public void The_credential_broker_tables_are_in_the_host_source_so_migrate_creates_them_before_the_rotation_router_reads_them()
    {
        var source = HostMigrations.Source();

        Assert.Contains("credential_broker", source.Namespaces());
        Assert.Contains(source.Load("credential_broker"), f => f.Name == "rotation_candidate");
    }

    [Fact]
    public void The_optional_wag_grant_detail_migration_is_in_the_host_source()
    {
        var source = HostMigrations.Source();

        Assert.Contains("credential_broker_wag_postgres", source.Namespaces());
        Assert.Contains(source.Load("credential_broker_wag_postgres"), f => f.Name.Contains("wag_grant_detail", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("hardware_probe", 2)]
    [InlineData("resource_ledger", 3)]
    [InlineData("resource_ledger_postgres", 1)]
    [InlineData("watchdog", 1)]
    [InlineData("sleep_wake", 1)]
    public void The_hardware_ledger_watchdog_and_sleep_wake_migrations_are_in_the_host_source(string ns, int files)
    {
        // Docs 74 and 75: the Postgres providers reuse the base modules' files, so the host must read those assemblies too.
        var source = HostMigrations.Source();

        Assert.Contains(ns, source.Namespaces());
        Assert.Equal(files, source.Load(ns).Count);
    }

    [Fact]
    public void Council_namespace_is_read_from_the_council_module_at_version_1()
    {
        var source = HostMigrations.Source();

        Assert.Contains("council", source.Namespaces());
        var files = source.Load("council");
        Assert.Contains(files, f => f.Version == 1 && f.Name == "council");
    }

    [Fact]
    public void The_first_run_seed_namespace_is_read_from_its_module()
    {
        var source = HostMigrations.Source();

        Assert.Contains("setup_firstrun", source.Namespaces());
        Assert.Contains(source.Load("setup_firstrun"), f => f.Version == 1 && f.Name == "firstrun_seed");
    }

    [Fact]
    public void Portability_import_job_migration_is_in_the_host_source()
    {
        var source = HostMigrations.Source();

        Assert.Contains("portability", source.Namespaces());
        var file = Assert.Single(source.Load("portability"), f => f.Version == 1);
        Assert.Equal("import_job", file.Name);
    }

    [Fact]
    public void Presence_agent_activity_migration_is_in_the_host_source()
    {
        var source = HostMigrations.Source();

        Assert.Contains("presence", source.Namespaces());
        Assert.Contains(source.Load("presence"), f => f.Version == 1 && f.Name == "agent_activity");
    }

    [Fact]
    public void Signin_handoff_code_migration_is_in_the_host_source()
    {
        var source = HostMigrations.Source();

        Assert.Contains("signin", source.Namespaces());
        Assert.Contains(source.Load("signin"), f => f.Version == 1 && f.Name == "handoff_code");
        Assert.Contains(source.Load("signin"), f => f.Version == 2 && f.Name == "admin_session");
    }

    [Fact]
    public void Host_plan_orders_the_portability_migration_after_common()
    {
        var plan = MigrationRunner.Plan(HostMigrations.Source(), MigrateCommand.CurrentProvider(), []);

        var common = plan.Select((f, i) => (f, i)).Where(x => x.f.Namespace == MigrationRunner.Common).Select(x => x.i).ToList();
        var portability = plan.Select((f, i) => (f, i)).First(x => x.f.Namespace == "portability").i;
        Assert.NotEmpty(common);
        Assert.True(common.Max() < portability);
    }

    [Fact]
    public void Agents_namespace_is_read_from_the_agents_module_at_version_1()
    {
        var source = HostMigrations.Source();

        Assert.Contains("agents", source.Namespaces());
        var files = source.Load("agents");
        Assert.Contains(files, f => f.Version == 1 && f.Name == "agent_first_run_seeds");
    }

    [Fact]
    public void Github_namespace_is_read_from_the_github_module_at_version_1()
    {
        var source = HostMigrations.Source();

        Assert.Contains("github", source.Namespaces());
        var files = source.Load("github");
        Assert.Contains(files, f => f.Version == 1 && f.Name == "github_tables");
    }

    [Fact]
    public void Gc_namespace_registers_the_pr_event_kind_after_common()
    {
        var source = HostMigrations.Source();

        var files = source.Load("gc");
        var file = Assert.Single(files, f => f.Name == "gc_event_kind_pr_event");
        Assert.Contains("'pr_event'", file.Sql);
    }

    [Fact]
    public void Account_approval_namespace_is_read_from_the_postgres_module_at_version_1()
    {
        var source = HostMigrations.Source();

        Assert.Contains("account_approval", source.Namespaces());
        Assert.Contains(source.Load("account_approval"), f => f.Version == 1 && f.Name == "account_approval");
    }

    [Fact]
    public void Host_plan_orders_the_account_approval_migration_after_common()
    {
        // The component id "account-approval" maps to the namespace "account_approval". Order is the planner's namespace ordering.
        var ordered = BazaarMigrationNamespaces.Order(HostMigrations.Source().Namespaces(), HostComponents.All.Select(c => c.Manifest));

        Assert.Equal(MigrationRunner.Common, ordered[0]);
        Assert.Contains("account_approval", ordered);
        Assert.True(ordered.ToList().IndexOf("account_approval") > 0);
    }

    [Fact]
    public void Mail_namespace_is_read_from_the_mail_module_at_version_21()
    {
        var source = HostMigrations.Source();
        Assert.Contains("mail", source.Namespaces());
        Assert.Contains(source.Load("mail"), f => f.Version == 21 && f.Name == "mail_core");
    }

    [Fact]
    public void Constellation_namespace_holds_0001_from_the_server_and_0002_to_0009_from_the_constellation_module()
    {
        var files = HostMigrations.Source().Load("constellation");

        Assert.Contains(files, f => f.Version == 1 && f.Name == "memory_graph");
        Assert.Contains(files, f => f.Version == 2 && f.Name == "memory_doc_id");
        Assert.Contains(files, f => f.Version == 3 && f.Name == "memory_read_log");
        Assert.Contains(files, f => f.Version == 4 && f.Name == "memory_spool");
        Assert.Contains(files, f => f.Version == 5 && f.Name == "memory_spool_seal");
        Assert.Contains(files, f => f.Version == 6 && f.Name == "memory_consolidation_cursor");
        Assert.Contains(files, f => f.Version == 7 && f.Name == "memory_inbox");
        Assert.Contains(files, f => f.Version == 8 && f.Name == "memory_title_tsv");
        Assert.Contains(files, f => f.Version == 9 && f.Name == "memory_spool_quarantine");
        Assert.Equal(9, files.Count);
    }

    [Fact]
    public void Psych_ward_namespace_is_read_from_the_psych_ward_module_at_version_1()
    {
        var source = HostMigrations.Source();

        Assert.Contains("psych_ward", source.Namespaces());
        Assert.Contains(source.Load("psych_ward"), f => f.Version == 1 && f.Name == "ward_and_vent");
    }
}
