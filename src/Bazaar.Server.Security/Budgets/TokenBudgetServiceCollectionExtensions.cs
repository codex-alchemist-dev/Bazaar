using Bazaar.Server.Security.KillSwitch;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Security.Budgets;

public static class TokenBudgetServiceCollectionExtensions
{
    // The section key is a proposal until the settings registry decides it. Changing it moves every operator's budget settings.
    /// <summary>Configuration section that holds <see cref="TokenBudgetOptions"/>. Proposed; not yet decided by the settings registry.</summary>
    public const string ConfigurationSection = "Bazaar:Safety:Budgets";

    /// <summary>
    /// Binds <see cref="TokenBudgetOptions"/> from the <see cref="ConfigurationSection"/> section of
    /// <paramref name="configuration"/>, validates them, and registers the token budget service. Keys at the root of
    /// <paramref name="configuration"/> are not read. Uses <see cref="TimeProvider.System"/> unless the host already
    /// registered one. Uses <see cref="UnavailableTokenBudgetStore"/> (every consumption is denied, health names the missing database; owner,
    /// 2026-12-06) unless the host registered an <see cref="ITokenBudgetStore"/> first; register a durable store before calling this.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">A bound window limit is below 1.</exception>
    // TODO(component): call from host composition when the component model (PR #125) merges. Not called yet, like AddBazaarRateLimits.
    public static IServiceCollection AddAgentTokenBudgets(this IServiceCollection services, IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(configuration);

        var options = configuration.GetSection(ConfigurationSection).Get<TokenBudgetOptions>() ?? new TokenBudgetOptions();
        options.Validate();

        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton(options);
        services.TryAddSingleton<ITokenBudgetStore>(sp => new UnavailableTokenBudgetStore(SafetyStoreDegradation.Report(sp, "token-budget")));
        services.TryAddSingleton<ITokenBudgetService, TokenBudgetService>();
        return services;
    }
}
