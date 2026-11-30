using Bazaar.Server.Engines.Abstractions;
using Bazaar.Server.Luau.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Luau;

public static class LuauServiceCollectionExtensions
{
    /// <summary>
    /// The DI key of this engine's <see cref="IProcessRunner"/>. Keyed per engine so the Luau and Godot runners never share one slot.
    /// The host may register its own runner under this key before the component runs.
    /// </summary>
    public const string ProcessRunnerKey = "luau";

    /// <summary>
    /// Registers <see cref="LuauToolOptions"/>, the process-backed <see cref="IProcessRunner"/> under <see cref="ProcessRunnerKey"/>
    /// and the <see cref="ILuauChecker"/> as singletons. The runner is added only when the host has not registered one under that key.
    /// Pass options to override the binary paths or timeout; otherwise the defaults apply.
    /// </summary>
    public static IServiceCollection AddBazaarLuau(this IServiceCollection services, LuauToolOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        LuauToolOptions toolOptions = options ?? new LuauToolOptions();
        services.AddSingleton(toolOptions);
        services.TryAddKeyedSingleton<IProcessRunner>(ProcessRunnerKey, (_, _) => new SystemLuauToolRunner(toolOptions.MaxOutputCharacters));
        services.AddSingleton<ILuauChecker>(sp => new LuauChecker(toolOptions, sp.GetRequiredKeyedService<IProcessRunner>(ProcessRunnerKey)));
        return services;
    }
}
