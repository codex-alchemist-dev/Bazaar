using Bazaar.Components.ManagedPostgres.Secrets;
using Bazaar.Server.Identity.Kek;

namespace Bazaar.Server.DatabaseConnection;

/// <summary>
/// The application role's password (doc 42 section 6.8), sealed under the identity KEK in its own file with its own purpose label, so a sealed
/// superuser file cannot be swapped in for it. Unusable where the host has no KEK.
/// </summary>
public sealed class KekSealedManagedRolePasswordStore : IManagedRolePasswordStore
{
    /// <summary>The purpose label bound to the application role's password.</summary>
    public const string Purpose = "bazaar:managed-postgres:application:v1";

    private readonly KekSealedManagedPasswordStore _inner;

    /// <param name="path">The sealed file.</param>
    /// <param name="kek">The identity KEK, or null when this host has none.</param>
    public KekSealedManagedRolePasswordStore(string path, Func<IKekProvider?> kek)
    {
        PathOf = path;
        _inner = new KekSealedManagedPasswordStore(path, kek, purpose: Purpose);
    }

    /// <inheritdoc />
    public bool IsUsable => _inner.Priority >= 0;

    /// <inheritdoc />
    public async Task<string?> LoadAsync(CancellationToken cancellationToken) => File.Exists(PathOf) ? await _inner.LoadAsync(cancellationToken) : null;

    /// <inheritdoc />
    public Task SaveAsync(string password, CancellationToken cancellationToken) => _inner.SaveAsync(password, cancellationToken);

    private string PathOf { get; }
}
