using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.WhatIf;

/// <summary>
/// Test-only bindings for What If. Production code never binds these: the host's fail-closed defaults stay in place there. Replace (not
/// TryAdd) so the fakes win over the production defaults whichever order the test registers them in.
/// </summary>
public static class WhatIfFakeRegistration
{
    /// <summary>Binds the in-memory run store, the deterministic fake runner, fork source and report sink.</summary>
    public static IServiceCollection AddBazaarWhatIfFakes(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.Replace(ServiceDescriptor.Singleton<IWhatIfRunStore, InMemoryWhatIfRunStore>());
        services.Replace(ServiceDescriptor.Singleton<ISandboxRunner, FakeSandboxRunner>());
        services.Replace(ServiceDescriptor.Singleton<IWhatIfForkSource, FakeWhatIfForkSource>());
        services.Replace(ServiceDescriptor.Singleton<IWhatIfReportSink, InMemoryWhatIfReportSink>());
        return services;
    }
}
