using Cdax.Core;
using Cdax.Database;

namespace Bazaar.Server.Data.Migrations;

/// <summary>
/// Bazaar's view of the migration namespaces (docs/design/BAZAAR-COMPONENTS.md section 5). The neutral rules live in
/// <see cref="Cdax.Database.MigrationNamespaces"/>; this class adds the host provider folders and the ordering by component graph.
/// </summary>
public static class BazaarMigrationNamespaces
{
    /// <summary>The shared, frozen namespace. Existing files stay here.</summary>
    public const string Common = Cdax.Database.MigrationNamespaces.Common;

    /// <summary>Host-specific folders. Only the folder matching the running host applies; the others are ignored.</summary>
    public static IReadOnlySet<string> ProviderFolders { get; } = new HashSet<string>(StringComparer.Ordinal) { "linux", "windows" };

    /// <summary>A valid name is snake_case; see <see cref="Cdax.Database.MigrationNamespaces.IsValid"/>.</summary>
    public static bool IsValid(string name) => Cdax.Database.MigrationNamespaces.IsValid(name);

    /// <summary>
    /// Orders namespaces for one run: <c>common</c> first, then the namespaces of components in <see cref="ComponentGraph.Order"/>
    /// order (dependencies first, ties by id), then every other namespace in ordinal name order.
    /// </summary>
    /// <exception cref="MigrationException">A namespace name is invalid, or two components share a namespace.</exception>
    /// <exception cref="ComponentGraphException">The component graph cannot start.</exception>
    public static IReadOnlyList<string> Order(IEnumerable<string> namespaces, IEnumerable<ComponentManifest> components) =>
        Cdax.Database.MigrationNamespaces.Order(namespaces, ComponentNamespaces(components));

    /// <summary>The migration namespaces of <paramref name="components"/> in dependency order.</summary>
    public static IReadOnlyList<string> ComponentNamespaces(IEnumerable<ComponentManifest> components) =>
        [.. ComponentGraph.Order(components).Select(m => m.MigrationNamespace)];
}
