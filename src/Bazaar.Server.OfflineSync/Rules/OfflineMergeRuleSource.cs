using Bazaar.OfflineSync;
using Bazaar.Server.Vault.Writes;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>
/// Builds one merge rule when everything it needs is registered, and nothing otherwise (doc 56 section 2: a missing
/// dependency disables only the rule for its data class, and the batch processor then reports
/// <see cref="OfflineOutcomeKind.ModuleUnavailable"/> for that class). A source resolves at first use, so it does not depend on
/// the order in which the host composes the modules that supply the rule's state.
/// </summary>
public interface IOfflineMergeRuleSource
{
    /// <summary>Creates the rule, or returns null when a dependency is not registered.</summary>
    /// <param name="services">The resolved service provider.</param>
    /// <returns>The rule, or null.</returns>
    IOfflineMergeRule? Create(IServiceProvider services);
}

/// <summary>Registration helpers for <see cref="IOfflineMergeRuleSource"/>.</summary>
public static class OfflineMergeRuleSources
{
    /// <summary>Registers a rule source built from <paramref name="create"/>.</summary>
    /// <param name="services">The service collection.</param>
    /// <param name="create">Returns the rule, or null when a dependency is absent.</param>
    /// <returns>The same collection.</returns>
    public static IServiceCollection AddOfflineMergeRuleSource(this IServiceCollection services, Func<IServiceProvider, IOfflineMergeRule?> create)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(create);
        services.AddSingleton<IOfflineMergeRuleSource>(new DelegateSource(create));
        return services;
    }

    /// <summary>Every rule: the registered rules plus those the sources can build.</summary>
    /// <param name="services">The resolved service provider.</param>
    /// <returns>The rules available on this server.</returns>
    public static IReadOnlyList<IOfflineMergeRule> ResolveAll(IServiceProvider services)
    {
        ArgumentNullException.ThrowIfNull(services);
        List<IOfflineMergeRule> rules = [.. services.GetServices<IOfflineMergeRule>()];
        foreach (var source in services.GetServices<IOfflineMergeRuleSource>())
        {
            IOfflineMergeRule? rule;
            try
            {
                rule = source.Create(services);
            }
            catch (InvalidOperationException)
            {
                // A registered dependency that cannot be built (a provider whose own dependency, such as the database, is missing)
                // counts as absent, so that class reports ModuleUnavailable instead of failing the whole processor.
                continue;
            }

            if (rule is not null)
            {
                rules.Add(rule);
            }
        }

        return rules;
    }

    /// <summary>The Vault commit rule: present only when a Vault merge engine and a review sink are registered.</summary>
    public static IOfflineMergeRule? VaultCommit(IServiceProvider sp)
    {
        var merger = sp.GetService<IVaultOfflineMerger>();
        if (merger is null && sp.GetService<IVaultOfflineMergeEngine>() is { } engine && sp.GetService<IReviewSink>() is { } review)
        {
            merger = new VaultOfflineMergerAdapter(engine, review, sp.GetService<TimeProvider>() ?? TimeProvider.System);
        }

        return merger is null ? null : new VaultCommitRule(merger);
    }

    /// <summary>The Kanban field rule: present only when the Kanban module supplies a transition checker.</summary>
    public static IOfflineMergeRule? KanbanField(IServiceProvider sp) =>
        sp.GetService<IKanbanFieldState>() is { } state && sp.GetService<ITransitionChecker>() is { } checker && sp.GetService<IReviewSink>() is { } review
            ? new KanbanFieldRule(state, checker, review)
            : null;

    /// <summary>The preference rule: present only when a safety key policy is registered.</summary>
    public static IOfflineMergeRule? Preference(IServiceProvider sp) =>
        sp.GetService<ILastWriterWinsState>() is { } state && sp.GetService<ISafetyKeyPolicy>() is { } safety && sp.GetService<IReviewSink>() is { } review
            ? new PreferenceRule(state, safety, review)
            : null;

    private sealed class DelegateSource(Func<IServiceProvider, IOfflineMergeRule?> create) : IOfflineMergeRuleSource
    {
        public IOfflineMergeRule? Create(IServiceProvider services) => create(services);
    }
}
