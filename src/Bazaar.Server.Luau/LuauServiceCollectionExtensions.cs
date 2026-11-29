using Bazaar.Server.EngineDispatch;
using Bazaar.Server.Engines.Abstractions;
using Bazaar.Server.Luau.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Luau;

public static class LuauServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="LuauToolOptions"/>, the process-backed runner for the Luau tools, the <see cref="ILuauChecker"/> and the
    /// <c>execute_luau</c> egress rule as singletons. Pass options to override the binary paths or timeout; otherwise the defaults apply.
    /// </summary>
    public static IServiceCollection AddBazaarLuau(this IServiceCollection services, LuauToolOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        LuauToolOptions toolOptions = options ?? new LuauToolOptions();
        services.AddSingleton(toolOptions);
        services.AddSingleton<ILuauChecker>(sp => new LuauChecker(toolOptions, sp.GetService<IProcessRunner>() ?? new SystemLuauToolRunner(toolOptions.MaxOutputCharacters)));
        services.AddSingleton<IEngineEgressRule, ExecuteLuauEgressRule>();
        return services;
    }
}
