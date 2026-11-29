using System.Runtime.Versioning;
using System.Security.Cryptography;

namespace Bazaar.Server.Identity.Kek;

/// <summary>The <c>dpapi</c> value of <c>identity.kek_provider</c> (doc 14). Windows hosts only.</summary>
public sealed class DpapiKekRegistration : IKekProviderRegistration
{
    public string Name => "dpapi";

    [SupportedOSPlatform("windows")]
    public IKekProvider Create(IServiceProvider? services, KekOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("identity.kek_provider 'dpapi' needs a Windows host. Use 'file' on this host (doc 14).");
        var mode = options.CreateIfMissing ? KekOpenMode.CreateIfMissing : KekOpenMode.OpenExisting;
        return DpapiKekProvider.Open(options.KeyPath, new DpapiKeyProtector(), mode);
    }
}

/// <summary>DPAPI keyring for the <c>file</c> provider's key file (doc 61 Q2), registered on Windows only.</summary>
public static class DpapiKekKeyring
{
    [SupportedOSPlatform("windows")]
    public static KeyProtectorKekKeyring Create() =>
        new(new DpapiKeyProtector("Bazaar.KEK.file.v1"u8, DataProtectionScope.CurrentUser), KeyProtectorKekKeyring.DpapiKind);
}
