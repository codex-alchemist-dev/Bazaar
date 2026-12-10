namespace Bazaar.Components.ManagedPostgres.Secrets;

/// <summary>Picks the one password store a managed cluster uses when several are registered.</summary>
public static class ManagedPasswordStores
{
    /// <summary>The usable store with the highest <see cref="IManagedPasswordStore.Priority"/>; the first registered wins a tie. Null when none is usable.</summary>
    public static IManagedPasswordStore? Pick(IEnumerable<IManagedPasswordStore> stores)
    {
        ArgumentNullException.ThrowIfNull(stores);
        IManagedPasswordStore? best = null;
        var bestPriority = int.MinValue;
        foreach (var store in stores)
        {
            var priority = store.Priority;
            if (priority < 0)
            {
                continue;
            }

            if (best is null || priority > bestPriority)
            {
                best = store;
                bestPriority = priority;
            }
        }

        return best;
    }
}

/// <summary>
/// Chooses the store on every call instead of once. A command that creates the KEK part-way through (<c>storage bootstrap</c>) must not pick
/// before the KEK exists, or it would keep the machine-keyed store while the host later reads the sealed one.
/// </summary>
public sealed class SelectedManagedPasswordStore(IReadOnlyCollection<IManagedPasswordStore> stores) : IManagedPasswordStore
{
    /// <inheritdoc />
    public int Priority => ManagedPasswordStores.Pick(stores)?.Priority ?? -1;

    /// <inheritdoc />
    public Task<string?> LoadAsync(CancellationToken cancellationToken) => Current().LoadAsync(cancellationToken);

    /// <inheritdoc />
    public Task SaveAsync(string password, CancellationToken cancellationToken) => Current().SaveAsync(password, cancellationToken);

    private IManagedPasswordStore Current() =>
        ManagedPasswordStores.Pick(stores) ?? throw new InvalidOperationException("Managed PostgreSQL needs a superuser password store, and none is usable.");
}
