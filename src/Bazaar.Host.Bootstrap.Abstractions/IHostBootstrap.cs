using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Host.Bootstrap;

/// <summary>
/// A small port the host calls once, before the service provider is built (docs/design/BAZAAR-COMPONENTS.md section 3.1, PROPOSED).
/// A component class implements it next to its module interface when it must act before enablement is evaluated, for example to add a
/// configuration source. The host finds implementers through its distribution list, so it names no feature type.
/// </summary>
public interface IHostBootstrap
{
    /// <summary>
    /// Runs once, in distribution order, whatever this component's own <c>Enabled</c> value. Must not need the database and must not read secrets.
    /// </summary>
    /// <param name="context">The host's configuration, service collection and manifest list.</param>
    void Bootstrap(HostBootstrapContext context);
}

/// <summary>What a bootstrap receives: configuration (so it can add a source), the service collection, and every manifest in the distribution.</summary>
/// <param name="Configuration">The host's configuration manager.</param>
/// <param name="Services">The host's service collection.</param>
/// <param name="Manifests">The manifests of every component in <c>distribution.json</c>.</param>
public sealed record HostBootstrapContext(ConfigurationManager Configuration, IServiceCollection Services, IReadOnlyList<ComponentManifest> Manifests);
