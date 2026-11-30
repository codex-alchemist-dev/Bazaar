using System.Text.Json;
using Bazaar.Server.Support.Abstractions;
using Cdax.Core;
using Cdax.Kodo.Modules;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Support.Tests;

/// <summary>Registration, defaults, settings and the health contract (doc 77 sections 15 and 17).</summary>
public sealed class RegistrationTests
{
    private static ServiceProvider Build(FakeAudit? audit = null, FakeTimeProvider? clock = null, bool bindStore = true)
    {
        var services = new ServiceCollection();
        if (bindStore)
        {
            services.AddSingleton<ITicketStore, InMemoryTicketStore>();
        }

        services.AddSingleton<Bazaar.Server.Security.Audit.IAuditLog>(audit ?? new FakeAudit());
        if (clock is not null)
        {
            services.AddSingleton<TimeProvider>(clock);
        }

        new SupportComponent().AddServices(services, new ConfigurationBuilder().Build());
        return services.BuildServiceProvider();
    }

    [Fact]
    public void The_manifest_names_the_module_and_its_dependencies()
    {
        var m = SupportComponent.ManifestDefinition;

        Assert.Equal("support", m.Id);
        Assert.Equal(ComponentKind.Feature, m.Kind);
        Assert.Equal(["audit", "identity"], m.DependsOn);
        Assert.False(m.EnabledByDefault);
        Assert.Contains("status-incidents", m.SoftDependsOn!);
        Assert.Equal("support", m.MigrationNamespace);
    }

    [Fact]
    public async Task The_module_resolves_with_defaults_where_humans_may_file_and_nobody_is_staff_until_roles_are_bound()
    {
        using var provider = Build();
        var service = provider.GetRequiredService<ITicketService>();

        Assert.IsType<FileOnlyCapabilityChecker>(provider.GetRequiredService<ISupportCapabilityChecker>());
        Assert.IsType<InMemoryTicketStore>(provider.GetRequiredService<ITicketStore>());
        Assert.NotNull(provider.GetRequiredService<ISupportReasonLinks>());
        Assert.NotNull(provider.GetRequiredService<AutoCloseSweep>());
        var filed = await service.CreateAsync(new NewTicket(TicketCategory.Question, "How do I?", "Please help."), Rig.Carol, CancellationToken.None);
        Assert.True(filed.Succeeded);
        var change = await service.ChangeStatusAsync(filed.Ticket!.Id, TicketStatus.Resolved, Rig.Owner, CancellationToken.None);
        Assert.Equal(TicketError.NotFound, change.Error);
    }

    [Fact]
    public void Every_setting_is_under_the_support_prefix_with_the_documented_defaults()
    {
        var names = new SupportSettingContribution().Settings.Select(s => s.Name).ToList();

        Assert.All(names, n => Assert.StartsWith("support.", n, StringComparison.Ordinal));
        Assert.Contains("support.auto_close_days", names);
        Assert.Contains("support.agent.max_open", names);
        Assert.Equal(14, SupportSettings.AutoCloseDays.Default);
        Assert.Equal(20, SupportSettings.UserMaxOpen.Default);
        Assert.Equal(3, SupportSettings.AgentMaxOpen.Default);
        Assert.True(SupportSettings.AgentFileEnabled.Default);
        Assert.True(SupportSettings.ReassignRequiresOwner.Default);
        Assert.False(SupportSettings.AttachmentsEnabled.Default);
        Assert.Equal(8000, SupportSettings.MessageMaxChars.Default);
        Assert.Equal(0, SupportSettings.RetentionDays.Default);
        Assert.Equal(["AccessRequest", "PlatformProblem"], SupportSettings.AgentCategories.Default);
        var defaults = new SupportOptions();
        Assert.Equal(14, defaults.AutoCloseDays);
        Assert.Equal([TicketCategory.AccessRequest, TicketCategory.PlatformProblem], defaults.AgentCategories);
    }

    [Fact]
    public void Loosening_a_floor_needs_owner_approval_and_the_shipped_values_do_not()
    {
        var operatorActor = new SettingActor(Cdax.Core.Principal.System("setup.plan"), SettingRole.Operator);
        using var widen = JsonDocument.Parse("""["AccessRequest","PlatformProblem","Problem"]""");
        using var keep = JsonDocument.Parse("""["AccessRequest","PlatformProblem"]""");
        using var off = JsonDocument.Parse("false");
        using var on = JsonDocument.Parse("true");

        Assert.Equal(SettingWriteOutcome.PendingApproval, SupportSettings.AgentCategories.Evaluate(operatorActor, widen.RootElement).Outcome);
        Assert.NotEqual(SettingWriteOutcome.PendingApproval, SupportSettings.AgentCategories.Evaluate(operatorActor, keep.RootElement).Outcome);
        Assert.Equal(SettingWriteOutcome.PendingApproval, SupportSettings.ReassignRequiresOwner.Evaluate(operatorActor, off.RootElement).Outcome);
        Assert.Equal(SettingWriteOutcome.PendingApproval, SupportSettings.AttachmentsEnabled.Evaluate(operatorActor, on.RootElement).Outcome);
    }

    [Fact]
    public async Task The_health_contract_warns_about_a_sweep_that_has_not_run_and_passes_once_it_has()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        using var provider = Build(clock: clock);
        var health = provider.GetRequiredService<IModuleHealth>();

        var live = await health.LivenessAsync(CancellationToken.None);
        var before = await health.ReadinessAsync(CancellationToken.None);
        _ = await provider.GetRequiredService<AutoCloseSweep>().RunAsync(CancellationToken.None);
        var after = await health.ReadinessAsync(CancellationToken.None);

        Assert.Equal("support", health.ModuleId);
        Assert.Equal(HealthStatus.Pass, live.Status);
        Assert.Equal(HealthStatus.Warn, before.Status);
        Assert.Contains("support.sweep.age", before.Reason!, StringComparison.Ordinal);
        Assert.Equal(HealthStatus.Pass, after.Status);
    }

    [Fact]
    public async Task A_stale_sweep_and_an_old_unassigned_ticket_each_warn_but_never_fail()
    {
        var clock = new FakeTimeProvider(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));
        using var provider = Build(clock: clock);
        var health = provider.GetRequiredService<IModuleHealth>();
        await provider.GetRequiredService<ITicketService>().CreateAsync(new NewTicket(TicketCategory.Problem, "Old", "b"), Rig.Carol, CancellationToken.None);
        _ = await provider.GetRequiredService<AutoCloseSweep>().RunAsync(CancellationToken.None);
        Assert.Equal(HealthStatus.Pass, (await health.ReadinessAsync(CancellationToken.None)).Status);

        clock.Advance(TimeSpan.FromHours(25));
        var ready = await health.ReadinessAsync(CancellationToken.None);

        Assert.Equal(HealthStatus.Warn, ready.Status);
        Assert.Contains("support.queue.oldest_unassigned_minutes", ready.Reason!, StringComparison.Ordinal);
        Assert.Contains("support.sweep.age", ready.Reason!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_unbound_store_fails_clearly_and_health_reports_not_wired()
    {
        using var provider = Build(bindStore: false);

        var e = Assert.Throws<InvalidOperationException>(() => provider.GetRequiredService<ITicketStore>());
        Assert.Contains("No ITicketStore is bound", e.Message, StringComparison.Ordinal);
        var ready = await provider.GetRequiredService<IModuleHealth>().ReadinessAsync(CancellationToken.None);
        Assert.Equal(HealthStatus.Warn, ready.Status);
        Assert.Contains("support.store", ready.Reason!, StringComparison.Ordinal);
        Assert.All(provider.GetServices<Microsoft.Extensions.Hosting.IHostedService>(), s => Assert.NotNull(s));
    }

    [Fact]
    public async Task The_self_test_does_not_change_anything()
    {
        using var provider = Build();
        var health = provider.GetRequiredService<IModuleHealth>();

        var quick = await health.SelfTestAsync(SelfTestScope.Quick, CancellationToken.None);

        Assert.NotEqual(HealthStatus.Fail, quick.Status);
        Assert.Empty((await provider.GetRequiredService<ITicketService>().ListAsync(new TicketQuery(), Rig.Carol, CancellationToken.None)).Items);
    }

    [Fact]
    public void The_migration_is_embedded_in_the_support_namespace_and_append_only_for_messages()
    {
        var assembly = typeof(SupportComponent).Assembly;
        var name = Assert.Single(assembly.GetManifestResourceNames(), n => n.EndsWith("0001_support.sql", StringComparison.Ordinal));
        using var reader = new StreamReader(assembly.GetManifestResourceStream(name)!);
        var sql = reader.ReadToEnd();

        Assert.Contains("components.support", name.Replace("Sql.components.", "components.", StringComparison.Ordinal), StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE support_ticket", sql, StringComparison.Ordinal);
        Assert.Contains("CREATE TABLE support_message", sql, StringComparison.Ordinal);
        Assert.Contains("PRIMARY KEY (ticket_id, seq, revision)", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("UPDATE support_message", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DELETE FROM support_message", sql, StringComparison.OrdinalIgnoreCase);
    }
}
