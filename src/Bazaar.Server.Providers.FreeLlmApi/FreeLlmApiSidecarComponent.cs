using Bazaar.Degradation;
using Bazaar.Server.Gateway.Adapters;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Gateway.FreeLlmApi;

/// <summary>
/// The FreeLLMAPI sidecar as a Bazaar Component. Its one public registration is <see cref="AddBazaarFreeLlmApiSidecar"/>, which only
/// host composition calls. It depends on the gateway's contract types only.
/// </summary>
public static class FreeLlmApiSidecarComponent
{
    /// <summary>Binds <c>Bazaar:Gateway:FreeLlmApi:Sidecar</c>, validates it at start and runs the managed process when enabled.</summary>
    public static IServiceCollection AddBazaarFreeLlmApiSidecar(this IServiceCollection services)
    {
        services.AddOptions<FreeLlmApiSidecarOptions>()
            .Configure<IServiceProvider>((options, sp) =>
                sp.GetService<IConfiguration>()?.GetSection(FreeLlmApiSidecarOptions.SectionName).Bind(options))
            .ValidateOnStart();
        services.TryAddSingleton<IValidateOptions<FreeLlmApiSidecarOptions>, FreeLlmApiSidecarOptionsValidator>();
        // The sidecar only feeds FreeLLMAPI routing through the OpenAI chat adapter. Without that adapter module it idles.
        services.AddHostedServiceOrIdle(
            "freellmapi",
            "sidecar",
            [typeof(IOpenAiChatAdapterFactory)],
            sp => ActivatorUtilities.CreateInstance<FreeLlmApiSidecarService>(sp));
        return services;
    }
}
