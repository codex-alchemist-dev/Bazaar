using Bazaar.Host.Database;
using Bazaar.Server.Host.Composition;

namespace Bazaar.Server.Host.Startup;

/// <summary>Finds the database provider through the distribution list, for start-up code that runs before the service provider exists (BAZAAR-COMPONENTS 3.4).</summary>
public static class HostDatabaseProviders
{
    /// <summary>The first <see cref="IHostDatabaseProvider"/> the distribution lists.</summary>
    /// <exception cref="InvalidOperationException">No component in the distribution provides a database.</exception>
    public static IHostDatabaseProvider Resolve() =>
        HostComponents.All.OfType<IHostDatabaseProvider>().FirstOrDefault()
        ?? throw new InvalidOperationException("No database provider is listed in the distribution.");
}
