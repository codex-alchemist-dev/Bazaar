using Bazaar.Server.Company;
using Bazaar.Server.Company.Postgres;
using Bazaar.Server.Git;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Setup.Constitution;
using Bazaar.Server.Setup.FirstRun;
using Bazaar.Server.Setup.FirstRun.Postgres;
using Bazaar.Server.Setup.Host;
using Bazaar.Server.Setup.Postgres;
using Bazaar.Server.Vault.Git;
using Cdax.Setup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Host.Tests;

/// <summary>Which apply steps the setup component registers (doc 45 section 1.3). No database is opened: the data source is never used.</summary>
public sealed class SetupComponentStepTests
{
    private static ServiceProvider Build(SetupComponent component, IReadOnlyDictionary<string, string?>? settings = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=none"));
        services.AddSingleton(Bazaar.Server.Settings.BuiltInSettingRegistries.WithContributions([]));
        services.AddSingleton<IAuditLog>(new NullAudit());
        // The constitution vault resolves IGitProvider, which the host composes from the Vault git provider.
        services.AddSingleton<IGitProvider>(new LibGit2GitProvider());
        component.AddServices(services, new ConfigurationBuilder().AddInMemoryCollection(settings ?? new Dictionary<string, string?>()).Build());
        return services.BuildServiceProvider();
    }

    [Fact]
    public void The_default_component_registers_the_company_owner_install_settings_model_sources_constitution_and_first_run_seed_steps()
    {
        using var provider = Build(new SetupComponent());

        var steps = provider.GetServices<ISetupStep>().OrderBy(step => step.Order).ToList();

        // The profile and the owner come first: the first-run seed finds the owner row. The instance id is born after the owner (order 132). The Constitution is drafted just before the
        // first-run seed, which needs a commit to accept.
        Assert.Equal(
            ["company.profile", "owner.create", "vault.default", "instance.identity", "constitution.seed", "firstrun.seed", "models.sources", "install.settings", "custody.hostconfig", "identity.kek.hostconfig"],
            steps.Select(step => step.Id));
        Assert.IsType<CompanyProfileStep>(steps[0]);
        Assert.IsType<OwnerStep>(steps[1]);
        Assert.IsType<Bazaar.Server.Setup.Vault.DefaultVaultStep>(steps[2]);
        Assert.IsType<Bazaar.Server.InstanceIdentity.InstanceIdentityStep>(steps[3]);
        Assert.IsType<ConstitutionSeedStep>(steps[4]);
        Assert.IsType<FirstRunSeedStep>(steps[5]);
        Assert.IsType<GatewaySourcesStep>(steps[6]);
        Assert.IsType<InstallSettingsStep>(steps[7]);
    }

    [Fact]
    public void The_company_stores_resolve_and_the_owner_step_covers_the_owner_sections_but_not_the_backup_owners()
    {
        using var provider = Build(new SetupComponent());

        Assert.IsType<PostgresCompanyProfileReader>(provider.GetRequiredService<ICompanyProfileReader>());
        Assert.IsType<PostgresCompanyProfileStore>(provider.GetRequiredService<ICompanyProfileStore>());
        Assert.IsType<PostgresOwnerStore>(provider.GetRequiredService<IOwnerStore>());
        var covered = provider.GetServices<ISetupStep>().SelectMany(step => step.Covers).ToHashSet(StringComparer.Ordinal);
        Assert.Contains("install.identity", covered);
        Assert.Contains("owner", covered);
        Assert.Contains("owner.recovery", covered);
        Assert.DoesNotContain("owner.backupOwners", covered);
    }

    [Fact]
    public void The_owner_step_runs_before_the_first_run_seed_that_needs_the_owner_row()
    {
        using var provider = Build(new SetupComponent());
        var steps = provider.GetServices<ISetupStep>().ToDictionary(step => step.Id, StringComparer.Ordinal);

        Assert.True(steps["owner.create"].Order < steps["constitution.seed"].Order);
        Assert.True(steps["owner.create"].Order < steps["firstrun.seed"].Order);
        Assert.True(steps["company.profile"].Order < steps["owner.create"].Order);
    }

    [Fact]
    public async Task The_constitution_vault_is_unconfigured_without_the_memory_vault_settings()
    {
        using var provider = Build(new SetupComponent());

        var vault = Assert.IsType<DeferredConstitutionVault>(provider.GetRequiredService<IConstitutionVault>());
        await Assert.ThrowsAsync<ConstitutionVaultException>(() => vault.EnsureAsync("# x", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void The_constitution_vault_is_the_git_vault_when_the_memory_vault_settings_are_set()
    {
        using var provider = Build(new SetupComponent(), new Dictionary<string, string?>
        {
            [ConstitutionVaultOptions.RepoPathKey] = Path.Combine(Path.GetTempPath(), "bazaar-unused-vault"),
            [ConstitutionVaultOptions.VaultIdKey] = Guid.NewGuid().ToString(),
            [ConstitutionVaultOptions.WriterNameKey] = "Writer",
            [ConstitutionVaultOptions.WriterEmailKey] = "writer@example.invalid",
        });

        Assert.IsType<DeferredConstitutionVault>(provider.GetRequiredService<IConstitutionVault>());
    }

    [Fact]
    public void The_first_run_seed_step_resolves_with_its_postgres_stores()
    {
        using var provider = Build(new SetupComponent());

        Assert.IsType<PostgresFirstRunStore>(provider.GetRequiredService<IFirstRunStore>());
        Assert.IsType<PostgresFirstRunOwner>(provider.GetRequiredService<IFirstRunOwner>());
        Assert.IsType<PostgresConstitutionAcceptance>(provider.GetRequiredService<IConstitutionAcceptance>());
        Assert.IsType<PostgresDefaultAgentRoutes>(provider.GetRequiredService<IDefaultAgentRoutes>());
        Assert.IsType<AuditLogFirstRunAudit>(provider.GetRequiredService<IFirstRunAudit>());
        Assert.NotNull(provider.GetRequiredService<FirstRunSeedStep>());
    }

    [Fact]
    public void The_first_run_section_is_covered_so_an_apply_is_not_held_for_it()
    {
        using var provider = Build(new SetupComponent());

        Assert.Contains(provider.GetServices<ISetupStep>(), step => step.Covers.Contains("extensions.firstRun"));
    }

    [Fact]
    public void Steps_passed_to_the_constructor_replace_the_defaults()
    {
        var own = new OwnStep();
        using var provider = Build(new SetupComponent([own]));

        Assert.Same(own, Assert.Single(provider.GetServices<ISetupStep>()));
    }

    [Fact]
    public async Task The_progress_list_reports_the_registered_steps_as_pending()
    {
        using var provider = Build(new SetupComponent());

        var snapshot = await provider.GetRequiredService<Bazaar.Server.Setup.Http.ISetupProgressSource>().GetAsync(TestContext.Current.CancellationToken);

        Assert.Contains(snapshot.Steps, progress => progress.Id == "install.settings");
        Assert.Contains(snapshot.Steps, progress => progress.Id == "company.profile");
        Assert.Contains(snapshot.Steps, progress => progress.Id == "owner.create");
        Assert.Contains(snapshot.Steps, progress => progress.Id == "firstrun.seed");
        Assert.Contains(snapshot.Steps, progress => progress.Id == "constitution.seed");
        Assert.Contains(snapshot.Steps, progress => progress.Id == "models.sources");
    }

    private sealed class NullAudit : IAuditLog
    {
        public Task AppendAsync(AuditEntry e, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class OwnStep : ISetupStep
    {
        public string Id => "own.step";

        public int Order => 1;

        public Task<SetupStepResult> ApplyAsync(SetupPlan plan, SetupApplyContext context, CancellationToken cancellationToken) =>
            Task.FromResult(SetupStepResult.Ok);
    }
}
