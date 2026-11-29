using Bazaar.Server.Identity.Kek;
using Bazaar.Server.Identity.Kek.OpenBao;
using Bazaar.Server.Identity.Kek.Tpm;

namespace Bazaar.Server.Host.Composition;

/// <summary>
/// The <c>identity.kek_provider</c> kinds this host composes (doc 14). The host, not the neutral KEK module, names the provider modules.
/// A kind is opened only when the setting selects it, and the OS check happens when a kind opens, so every module is listed here.
/// Used by the static open paths (volume, storage and KEK commands) that run before the container is built; the container gets the same
/// registrations from the module components in <c>HostComponents</c>.
/// </summary>
public static class HostKekProviders
{
    public static IReadOnlyList<IKekProviderRegistration> All { get; } =
    [
        new Bazaar.Server.Identity.Kek.DpapiKekRegistration(),
        new TpmKekRegistration(),
        new OpenBaoKekRegistration(),
    ];
}
