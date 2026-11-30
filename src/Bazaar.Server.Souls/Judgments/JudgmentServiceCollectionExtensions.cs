using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Souls.Judgments;

/// <summary>Registration for the judgment writer. A host that composes it without the Souls component must register <see cref="IDecisionFileWriter"/>.</summary>
public static class JudgmentServiceCollectionExtensions
{
    /// <summary>
    /// Registers <see cref="JudgmentWriter"/> over the GC log writer (<c>AddGcLog</c>) and the body codec. The default
    /// <see cref="IDecisionFileWriter"/> is <see cref="VaultDecisionFileWriter"/>, registered by the Souls component.
    /// </summary>
    public static IServiceCollection AddJudgmentWriter(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.AddSingleton<IGcJudgmentPoster, GcLogJudgmentPoster>();
        services.AddSingleton<JudgmentWriter>();
        return services;
    }
}
