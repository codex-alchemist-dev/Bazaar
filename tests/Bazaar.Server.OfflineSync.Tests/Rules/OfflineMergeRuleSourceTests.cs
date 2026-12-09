using Bazaar.OfflineSync;
using Bazaar.Server.OfflineSync.Rules;
using Bazaar.Server.Vault.Writes;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.OfflineSync.Tests.Rules;

/// <summary>Doc 56 section 2: a rule whose dependency is not registered is absent, so only that data class reports ModuleUnavailable.</summary>
public sealed class OfflineMergeRuleSourceTests
{
    private static ServiceProvider Host(Action<IServiceCollection> configure)
    {
        var services = new ServiceCollection();
        services.AddBazaarOfflineSync();
        services.AddOfflineMergeRuleSource(OfflineMergeRuleSources.VaultCommit);
        services.AddOfflineMergeRuleSource(OfflineMergeRuleSources.KanbanField);
        services.AddOfflineMergeRuleSource(OfflineMergeRuleSources.Preference);
        configure(services);
        return services.BuildServiceProvider();
    }

    private static HashSet<OfflineDataClass> Classes(ServiceProvider sp) =>
        [.. OfflineMergeRuleSources.ResolveAll(sp).Select(static r => r.DataClass)];

    [Fact]
    public void With_no_other_module_no_optional_rule_exists()
    {
        using var sp = Host(static _ => { });

        Assert.Empty(Classes(sp));
    }

    [Fact]
    public void Vault_commit_rule_appears_once_an_engine_and_review_sink_are_registered()
    {
        using var sp = Host(static s => s
            .AddSingleton<IVaultOfflineMergeEngine>(new Engine())
            .AddSingleton<IReviewSink>(new Sink()));

        Assert.Contains(OfflineDataClass.VaultCommit, Classes(sp));
    }

    [Fact]
    public void Vault_commit_rule_is_absent_when_the_engine_is_missing()
    {
        using var sp = Host(static s => s.AddSingleton<IReviewSink>(new Sink()));

        Assert.DoesNotContain(OfflineDataClass.VaultCommit, Classes(sp));
    }

    [Fact]
    public void Kanban_field_and_preference_rules_need_their_policy_services()
    {
        using var sp = Host(static s => s
            .AddSingleton<IReviewSink>(new Sink())
            .AddSingleton<IKanbanFieldState>(new InMemoryKanbanFieldState())
            .AddSingleton<ILastWriterWinsState>(new InMemoryLastWriterWinsState())
            .AddSingleton<ITransitionChecker>(new FakeTransitionChecker())
            .AddSingleton<ISafetyKeyPolicy>(new FixedSafetyPolicy("k")));

        var classes = Classes(sp);
        Assert.Contains(OfflineDataClass.KanbanField, classes);
        Assert.Contains(OfflineDataClass.Preference, classes);
    }

    [Fact]
    public void Kanban_field_rule_is_absent_without_a_transition_checker()
    {
        using var sp = Host(static s => s
            .AddSingleton<IReviewSink>(new Sink())
            .AddSingleton<IKanbanFieldState>(new InMemoryKanbanFieldState()));

        Assert.DoesNotContain(OfflineDataClass.KanbanField, Classes(sp));
    }

    [Fact]
    public void Processor_is_built_from_the_sources()
    {
        using var sp = Host(static s => s
            .AddSingleton<IVaultOfflineMergeEngine>(new Engine())
            .AddSingleton<IReviewSink>(new Sink()));

        Assert.NotNull(sp.GetRequiredService<OfflineSyncProcessor>());
    }

    private sealed class Engine : IVaultOfflineMergeEngine
    {
        public ValueTask<VaultOfflineMergeResult> MergeAsync(VaultOfflineMergeRequest request, CancellationToken ct) =>
            ValueTask.FromResult<VaultOfflineMergeResult>(new VaultOfflineMergeResult.Merged("a"));
    }

    private sealed class Sink : IReviewSink
    {
        public ValueTask OpenAsync(ReviewItem item, CancellationToken cancellationToken) => ValueTask.CompletedTask;
    }
}
