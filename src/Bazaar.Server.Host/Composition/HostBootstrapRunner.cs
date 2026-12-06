using Bazaar.Host.Bootstrap;
using Cdax.Core.Hosting;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// Calls the host bootstrap port (docs/design/BAZAAR-COMPONENTS.md section 3.1, PROPOSED) once, before the service provider is built.
/// The host names no feature type: it finds implementers in the distribution list it already loads.
/// </summary>
public static class HostBootstrapRunner
{
    /// <summary>Runs every <see cref="IHostBootstrap"/> among <paramref name="components"/>, in order. A bootstrap that throws is skipped with a short code, never stopping the host.</summary>
    /// <param name="builder">The host builder.</param>
    /// <param name="components">The distribution list.</param>
    /// <param name="error">Where the one-line failure code goes (defaults to standard error).</param>
    /// <returns>The same builder.</returns>
    public static WebApplicationBuilder RunHostBootstrap(this WebApplicationBuilder builder, IReadOnlyList<ICdaxModule> components, TextWriter? error = null)
    {
        ArgumentNullException.ThrowIfNull(builder);
        ArgumentNullException.ThrowIfNull(components);
        var context = new HostBootstrapContext(builder.Configuration, builder.Services, [.. components.Select(c => c.Manifest)]);
        foreach (var component in components)
        {
            if (component is not IHostBootstrap bootstrap)
            {
                continue;
            }

            try
            {
                bootstrap.Bootstrap(context);
            }
            catch (Exception ex) when (ex is not OutOfMemoryException)
            {
                // The code names the component and the exception type only, never exception text (it could carry a path or a value).
                (error ?? Console.Error).WriteLine($"host_bootstrap_failed component={component.Manifest.Id} type={ex.GetType().Name}");
            }
        }

        return builder;
    }
}
