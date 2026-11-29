namespace Bazaar.Contracts.Persistence;

/// <summary>
/// Marks a store that keeps its data in process memory only (an in-memory default or an empty stand-in). A host outside
/// Development must not run with one registered: the data would vanish on restart. The Host refuses to start in that case
/// unless <c>Bazaar:Host:AllowVolatileStores</c> is set (docs/design/04, "Database, Postgres and SQL modules").
/// </summary>
public interface IVolatileStore
{
}
