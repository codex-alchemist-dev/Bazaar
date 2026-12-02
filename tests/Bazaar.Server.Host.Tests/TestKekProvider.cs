using Bazaar.Server.Identity.Kek;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Bazaar.Server.Host.Tests;

internal static class TestKekProviderExtensions
{
    /// <summary>
    /// Replaces the host's <see cref="IKekProvider"/> with <see cref="TestKek"/>. A graph test that resolves the secret store would
    /// otherwise open the real file KEK, which on a host with no OS keyring (a headless Linux container) records a custody warning in
    /// the audit log, and these tests point the database at a name that does not exist. The result must not depend on the machine's keyring.
    /// Call it after <c>AddBazaarHostApplication</c>.
    /// </summary>
    public static IServiceCollection ReplaceKekProviderWithTestKek(this IServiceCollection services)
    {
        services.RemoveAll<IKekProvider>();
        services.AddSingleton<IKekProvider>(new TestKek());
        return services;
    }
}
