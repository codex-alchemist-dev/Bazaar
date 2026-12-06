using System.Text.Json;
using Cdax.Core;
using Cdax.Settings;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Reimport.Tests;

/// <summary>The module's manifest, settings and fail-closed bindings (doc 76 sections 6.1, 6.8, 6.10).</summary>
public sealed class ReimportComponentTests
{
    private static readonly SettingActor _operator = new(Principal.User("setup-plan"), SettingRole.Operator);
    private static readonly SettingActor _owner = new(Principal.User("owner"), SettingRole.Operator | SettingRole.Owner);
    private static readonly SettingRegistry _registry = SettingRegistry.Combine([], [new ReimportSettingContribution()]);

    private static SettingEvaluation Eval(string name, string json, SettingActor? actor = null)
    {
        Assert.True(_registry.TryGet(name, out var definition));
        using var doc = JsonDocument.Parse(json);
        return definition!.Evaluate(actor ?? _operator, doc.RootElement);
    }

    [Fact]
    public void The_manifest_is_the_documented_optional_feature()
    {
        var m = ReimportComponent.ManifestDefinition;
        Assert.Equal("reimport", m.Id);
        Assert.Equal(ComponentKind.Feature, m.Kind);
        Assert.False(m.EnabledByDefault);
        Assert.Equal(["audit"], m.DependsOn);
        Assert.Equal(["portability", "export-framework", "gc", "vault", "ryusei", "kodo", "narrative"], m.Soft);
        Assert.Equal("reimport", m.MigrationNamespace);
        Assert.False(string.IsNullOrWhiteSpace(m.Description));
        Assert.NotEmpty(m.TagList);
    }

    [Fact]
    public void The_sql_migrations_ship_embedded_in_the_reimport_namespace()
    {
        var names = typeof(ReimportComponent).Assembly.GetManifestResourceNames().Where(n => n.EndsWith(".sql", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
        Assert.Equal(4, names.Count);
        Assert.All(names, n => Assert.Contains("reimport", n, StringComparison.Ordinal));
        Assert.Contains(names, n => n.EndsWith("0001_snapshot.sql", StringComparison.Ordinal));
        Assert.Contains(names, n => n.EndsWith("0002_session.sql", StringComparison.Ordinal));
        Assert.Contains(names, n => n.EndsWith("0004_session_error.sql", StringComparison.Ordinal));
    }

    [Fact]
    public void The_contribution_registers_exactly_the_documented_keys()
    {
        var names = new ReimportSettingContribution().Settings.Select(d => d.Name).Order(StringComparer.Ordinal).ToArray();
        Assert.Equal(
        [
            "reimport.allow_on_behalf_of", "reimport.auto_resolve", "reimport.commit_clean_first", "reimport.group_confirm_required",
            "reimport.max_conflicts_per_session", "reimport.require_token", "reimport.session_ttl_days", "reimport.vault_branch_retention_days",
        ], names);
    }

    [Theory]
    [InlineData("reimport.require_token")]
    [InlineData("reimport.group_confirm_required")]
    public void The_fixed_invariants_cannot_be_turned_off(string key)
    {
        Assert.NotEqual(SettingWriteOutcome.Accepted, ToOutcome(Eval(key, "false")));
        Assert.Equal(SettingWriteOutcome.Accepted, ToOutcome(Eval(key, "true")));
    }

    [Fact]
    public void Auto_resolve_has_one_value_and_no_other_is_accepted()
    {
        Assert.Equal(ReimportAutoResolve.Off, ReimportSettings.AutoResolve.Default);
        Assert.Single(Enum.GetValues<ReimportAutoResolve>());
        Assert.NotEqual(SettingWriteOutcome.Accepted, ToOutcome(Eval("reimport.auto_resolve", "\"last_write_wins\"")));
    }

    [Theory]
    [InlineData("reimport.session_ttl_days", "0")]
    [InlineData("reimport.max_conflicts_per_session", "99")]
    [InlineData("reimport.vault_branch_retention_days", "6")]
    public void Floors_are_enforced(string key, string json)
    {
        Assert.NotEqual(SettingWriteOutcome.Accepted, ToOutcome(Eval(key, json)));
    }

    [Fact]
    public void Defaults_are_the_documented_ones()
    {
        var d = new DefaultReimportSettings();
        Assert.True(d.CommitCleanFirst);
        Assert.Equal(30, d.SessionTtlDays);
        Assert.True(d.AllowOnBehalfOf);
        Assert.Equal(20000, d.MaxConflictsPerSession);
    }

    private static SettingWriteOutcome ToOutcome(SettingEvaluation e) => e.Outcome;

    [Fact]
    public async Task The_default_wiring_fails_closed_for_tokens_scanning_and_delegation()
    {
        var services = new ServiceCollection();
        services.AddSingleton<Bazaar.Server.Security.Audit.IAuditLog, RecordingAuditLog>();
        services.AddSingleton<ISnapshotStore, InMemorySnapshotStore>();
        services.AddSingleton<IReimportSessionStore, InMemoryReimportSessionStore>();
        new ReimportComponent().AddServices(services, new ConfigurationBuilder().Build());
        await using var sp = services.BuildServiceProvider();
        var token = await sp.GetRequiredService<ISnapshotTokenVerifier>().VerifyAsync("anything", DateTimeOffset.UnixEpoch, TestContext.Current.CancellationToken);
        Assert.False(token.Valid);
        Assert.False((await sp.GetRequiredService<IReimportContentScanner>().ScanAsync(new ReimportSubmission(Principal.User("a"), "t", "h", []), TestContext.Current.CancellationToken)).Clean);
        Assert.False(await sp.GetRequiredService<IOnBehalfOfAuthorizer>().MayActForAsync(Principal.User("a"), Principal.User("b"), TestContext.Current.CancellationToken));
    }
}

public sealed class ReimportUnboundTests
{
    [Fact]
    public void Without_bound_stores_the_service_fails_at_resolve_time_rather_than_using_memory()
    {
        var services = new ServiceCollection();
        services.AddSingleton<Bazaar.Server.Security.Audit.IAuditLog, RecordingAuditLog>();
        new ReimportComponent().AddServices(services, new ConfigurationBuilder().Build());
        using var sp = services.BuildServiceProvider();
        Assert.Throws<InvalidOperationException>(() => sp.GetRequiredService<IReimportService>());
    }
}
