using Bazaar.Server.Identity.Kek;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.CredentialBroker.Rotation.Postgres;

/// <summary>
/// Opens KEK providers by kind from the host's key root (<c>Bazaar:Host:BootRoot</c>, else <c>Bazaar:Host:DataRoot</c>, as the KEK module does)
/// through <see cref="KekProviderFactory"/> and the registered provider modules. Only the kinds that keep a key file of their own are supported
/// (<c>file</c>, <c>dpapi</c>, <c>tpm</c>): a candidate needs a key of its own that a rotation can create and later remove.
/// </summary>
internal sealed class HostScopeKekOpener(IConfiguration configuration, IEnumerable<IKekProviderRegistration> registrations, IServiceProvider services) : IScopeKekOpener
{
    private static readonly string[] _supported = ["file", "dpapi", "tpm"];

    /// <summary>True when a candidate of this kind can be created and removed by a rotation.</summary>
    public static bool IsSupportedKind(string kind) => _supported.Contains(kind, StringComparer.Ordinal);

    /// <inheritdoc />
    public IKekProvider Open(string kind, bool create)
    {
        EnsureSupported(kind);
        var pcrs = string.IsNullOrWhiteSpace(configuration[KekComponent.BootRootKey]) ? configuration[KekComponent.TpmPcrsKey] ?? "7" : null;
        return KekProviderFactory.Create(kind, Root(), create ? KekOpenMode.CreateIfMissing : KekOpenMode.OpenExisting, registrations, services, pcrs);
    }

    /// <inheritdoc />
    public bool KeyExists(string kind)
    {
        EnsureSupported(kind);
        return File.Exists(KekProviderFactory.KeyPathFor(kind, Root()));
    }

    /// <inheritdoc />
    public void DeleteKey(string kind)
    {
        EnsureSupported(kind);
        try
        {
            File.Delete(KekProviderFactory.KeyPathFor(kind, Root()));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Best effort: an unused key file is harmless, and the next candidate of the kind is refused while it exists.
        }
    }

    private string Root() =>
        configuration[KekComponent.BootRootKey] is { Length: > 0 } boot && !string.IsNullOrWhiteSpace(boot)
            ? boot
            : configuration[KekComponent.DataRootKey] is { Length: > 0 } data && !string.IsNullOrWhiteSpace(data)
                ? data
                : throw new InvalidOperationException($"{KekComponent.BootRootKey} or {KekComponent.DataRootKey} is required to open a KEK.");

    private static void EnsureSupported(string kind)
    {
        if (!IsSupportedKind(kind))
        {
            throw new NotSupportedException($"A scope-key rotation candidate of KEK provider kind '{kind}' is not supported; use one of: {string.Join(", ", _supported)}.");
        }
    }
}
