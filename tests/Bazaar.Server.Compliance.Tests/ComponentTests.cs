using System.Text.Json;
using Bazaar.Erasure.Abstractions;
using Cdax.Core;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Compliance.Tests;

public sealed class ComponentTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public void The_manifest_names_its_description_tags_and_contract()
    {
        var m = ComplianceComponent.ManifestDefinition;

        Assert.Equal("compliance", m.Id);
        Assert.False(string.IsNullOrWhiteSpace(m.Description));
        Assert.Contains("compliance", m.Tags!);
        Assert.Contains("feature:compliance", m.Provides);
    }

    private static SettingEvaluation Eval(SettingDefinition definition, string json)
    {
        using var doc = JsonDocument.Parse(json);
        return definition.Evaluate(new SettingActor(Principal.User("owner"), SettingRole.Owner), doc.RootElement);
    }

    [Fact]
    public void Settings_have_the_documented_defaults_and_validation()
    {
        Assert.Equal(30, ComplianceSettings.DsrDueDays.Default);
        Assert.Equal(string.Empty, ComplianceSettings.ReportOverlayDirectory.Default);
        Assert.All(ComplianceSettings.All, d =>
        {
            Assert.Equal(SettingScope.Install, d.Scope);
            Assert.Equal(SettingRole.Owner, d.WhoMayChange);
        });
        Assert.Equal(ComplianceSettingNames.DsrDueDays, ComplianceSettings.DsrDueDays.Name);
        Assert.Equal(ComplianceSettingNames.ReportOverlayDirectory, ComplianceSettings.ReportOverlayDirectory.Name);
        Assert.Equal(["compliance.dsr.due_days", "compliance.reports.overlay_dir"], new ComplianceSettingContribution().Settings.Select(d => d.Name).Order(StringComparer.Ordinal));
        Assert.Equal(SettingWriteOutcome.Accepted, Eval(ComplianceSettings.DsrDueDays, "14").Outcome);
        Assert.Equal(SettingWriteOutcome.Accepted, Eval(ComplianceSettings.DsrDueDays, "30").Outcome);
        Assert.Equal(SettingWriteOutcome.Rejected, Eval(ComplianceSettings.DsrDueDays, "0").Outcome);
        Assert.Equal(SettingWriteOutcome.Rejected, Eval(ComplianceSettings.DsrDueDays, "366").Outcome);
        // Lengthening the due date past the shipped 30 days loosens a floor, so it waits for the owner.
        Assert.Equal(SettingWriteOutcome.PendingApproval, Eval(ComplianceSettings.DsrDueDays, "45").Outcome);
        Assert.Equal(SettingWriteOutcome.Accepted, Eval(ComplianceSettings.ReportOverlayDirectory, "\"/etc/overlays\"").Outcome);
        Assert.Equal(SettingWriteOutcome.Rejected, Eval(ComplianceSettings.ReportOverlayDirectory, "\"a\\u0000b\"").Outcome);
    }

    [Fact]
    public async Task Without_a_store_the_composed_engine_is_unavailable_and_the_defaults_fail_closed()
    {
        var services = new ServiceCollection();
        new ComplianceComponent().AddServices(services, new ConfigurationBuilder().Build());
        await using var provider = services.BuildServiceProvider();

        Assert.False(provider.GetRequiredService<IDsrService>().IsAvailable);
        var export = await provider.GetRequiredService<IDataSubjectExporter>().ExportAsync(Guid.NewGuid(), "human:x", Ct);
        Assert.False(export.Succeeded);
        Assert.Equal("exporter_not_configured", export.RefusalReason);
        var processors = provider.GetRequiredService<IProcessorRegistry>();
        Assert.False(processors.IsConfigured);
        Assert.Empty(processors.Processors);
        Assert.Null(provider.GetService<IDsrStore>());
        Assert.Null(provider.GetService<IOwnerErasureService>());
        Assert.Contains(provider.GetServices<ISettingContribution>(), c => c is ComplianceSettingContribution);
    }

    [Fact]
    public void With_a_store_audit_and_settings_the_composed_engine_is_available()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IDsrStore>(new TestDsrStore());
        services.AddSingleton<Bazaar.Server.Security.Audit.IAuditLog>(new CapturingAuditLog());
        services.AddSingleton<ISettingStore>(new TestSettingStore());
        new ComplianceComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        Assert.True(provider.GetRequiredService<IDsrService>().IsAvailable);
        Assert.NotNull(provider.GetRequiredService<IComplianceReportGenerator>());
    }
}
