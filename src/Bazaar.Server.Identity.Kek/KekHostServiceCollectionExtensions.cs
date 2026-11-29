using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Identity.Kek;

public static class KekHostServiceCollectionExtensions
{
    /// <summary>
    /// Binds <see cref="KekHostOptions"/> from the <c>Bazaar:Host</c> section, validates it on start and logs whether a KEK reference is set.
    /// The host composition root calls this once; the KEK itself is registered by <see cref="KekComponent"/> through the kernel (doc 14).
    /// </summary>
    public static IServiceCollection AddKekHostOptions(this IServiceCollection services, IConfiguration configuration)
    {
        // Reads the one key directly rather than Bind<T>, which this AOT-compatible module cannot call (same keys and values).
        var section = configuration.GetSection(KekHostOptions.SectionName);
        services.AddOptions<KekHostOptions>()
            .Configure(options => options.KekReference = section[nameof(KekHostOptions.KekReference)])
            .ValidateOnStart();
        services.AddSingleton<IValidateOptions<KekHostOptions>, KekHostOptionsValidator>();
        services.AddHostedService<KekHostOptionsLogger>();
        return services;
    }
}
