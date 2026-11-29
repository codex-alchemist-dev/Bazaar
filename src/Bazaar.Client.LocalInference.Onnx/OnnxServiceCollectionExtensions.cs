using Bazaar.Client.LocalInference.Onnx;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Client.LocalInference;

/// <summary>
/// Registration for the ONNX Runtime CPU provider (doc 31). Call it after <c>AddBazaarLocalInference</c>: the core stays
/// free of ONNX Runtime, and a host picks the provider it ships.
/// </summary>
public static class OnnxServiceCollectionExtensions
{
    /// <summary>Adds the ONNX Runtime CPU execution provider. Existing registrations are kept.</summary>
    public static IServiceCollection AddBazaarOnnxCpuProvider(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        services.TryAddSingleton<IExecutionProviderSelector>(sp => new OnnxCpuProvider(sp.GetRequiredService<LocalModelStore>()));

        return services;
    }
}
