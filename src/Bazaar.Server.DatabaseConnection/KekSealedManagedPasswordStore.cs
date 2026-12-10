using System.Text;
using Bazaar.Components.ManagedPostgres.Secrets;
using Bazaar.Server.Identity.Kek;

namespace Bazaar.Server.DatabaseConnection;

/// <summary>
/// The managed cluster's superuser password, sealed under the identity KEK (doc 42 section 6.8, doc 14). The file holds the KEK id and the
/// provider's wrapped bytes in the <see cref="KekSealedValue"/> layout and nothing else, so custody (dpapi, file, tpm, openbao) is the one
/// the rest of the install already has. Where no KEK exists (a development host with the volume opt-out) the store reports itself unusable and the
/// machine-keyed store stays in charge. An older machine-keyed file is read once, sealed, and removed.
/// </summary>
public sealed class KekSealedManagedPasswordStore : IManagedPasswordStore
{
    /// <summary>Priority above the machine-keyed and DPAPI stores, which keep the default 0.</summary>
    public const int SealedPriority = 100;

    /// <summary>The purpose label bound to the superuser password.</summary>
    public const string SuperuserPurpose = "bazaar:managed-postgres:superuser:v1";

    private readonly byte[] _associatedData;
    private readonly string _path;
    private readonly Func<IKekProvider?> _kek;
    private readonly Func<CancellationToken, Task<string?>> _loadLegacy;
    private readonly Action _removeLegacy;

    /// <param name="path">The sealed file.</param>
    /// <param name="kek">The identity KEK, or null when this host has none. Called on each use and never cached.</param>
    /// <param name="loadLegacy">Reads the password from the older store, or returns null. Null means there is no older store.</param>
    /// <param name="removeLegacy">Deletes the older store once the sealed file is written.</param>
    public KekSealedManagedPasswordStore(
        string path,
        Func<IKekProvider?> kek,
        Func<CancellationToken, Task<string?>>? loadLegacy = null,
        Action? removeLegacy = null,
        string purpose = SuperuserPurpose)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        _associatedData = Encoding.UTF8.GetBytes(purpose);
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(kek);
        _path = path;
        _kek = kek;
        _loadLegacy = loadLegacy ?? (static _ => Task.FromResult<string?>(null));
        _removeLegacy = removeLegacy ?? (static () => { });
    }

    /// <inheritdoc />
    public int Priority => TryKek() is null ? -1 : SealedPriority;

    /// <inheritdoc />
    public async Task<string?> LoadAsync(CancellationToken cancellationToken)
    {
        var kek = RequireKek();
        if (File.Exists(_path))
        {
            var blob = await File.ReadAllBytesAsync(_path, cancellationToken);
            if (!KekSealedValue.TryParse(blob, out var kekId, out var wrapped))
            {
                throw new InvalidDataException("The sealed managed password file is damaged.");
            }

            var plain = await kek.UnwrapAsync(kekId, wrapped, _associatedData, cancellationToken);
            try
            {
                return Encoding.UTF8.GetString(plain);
            }
            finally
            {
                Array.Clear(plain);
            }
        }

        // First read after an upgrade: move the older machine-keyed password under the KEK, then drop the older file.
        var legacy = await _loadLegacy(cancellationToken);
        if (legacy is null)
        {
            return null;
        }

        await SaveAsync(legacy, cancellationToken);
        _removeLegacy();
        return legacy;
    }

    /// <inheritdoc />
    public async Task SaveAsync(string password, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrEmpty(password);
        var kek = RequireKek();
        var plain = Encoding.UTF8.GetBytes(password);
        byte[] sealedBytes;
        try
        {
            var wrapped = await kek.WrapAsync(plain, _associatedData, cancellationToken);
            sealedBytes = KekSealedValue.Compose(kek.KekId, wrapped);
        }
        finally
        {
            Array.Clear(plain);
        }

        // Beside the target, then moved into place: a crash never leaves a half-written file. Owner-only from creation.
        var folder = Path.GetDirectoryName(Path.GetFullPath(_path));
        if (!string.IsNullOrEmpty(folder))
        {
            if (OperatingSystem.IsWindows())
            {
                Directory.CreateDirectory(folder);
            }
            else
            {
                Directory.CreateDirectory(folder, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            }
        }

        var temp = $"{_path}.{Guid.NewGuid():N}.tmp";
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None, Options = FileOptions.Asynchronous };
        if (!OperatingSystem.IsWindows())
        {
            options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        }

        try
        {
            await using (var stream = new FileStream(temp, options))
            {
                await stream.WriteAsync(sealedBytes, cancellationToken);
                await stream.FlushAsync(cancellationToken);
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, _path, overwrite: true);
        }
        catch
        {
            try
            {
                File.Delete(temp);
            }
            catch (IOException)
            {
            }

            throw;
        }
    }

    private IKekProvider? TryKek()
    {
        try
        {
            return _kek();
        }
        catch (KekMissingException)
        {
            return null;
        }
    }

    private IKekProvider RequireKek() =>
        TryKek() ?? throw new InvalidOperationException("The managed password store is sealed under the identity KEK, and this host has none.");
}
