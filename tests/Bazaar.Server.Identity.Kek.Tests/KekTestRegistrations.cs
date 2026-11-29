using Bazaar.Server.Identity.Kek.Tpm;

namespace Bazaar.Server.Identity.Kek.Tests;

/// <summary>The provider registrations the KEK tests open with: the modules a Linux or Windows host composes, minus OpenBao.</summary>
internal static class KekTestRegistrations
{
    public static IKekProviderRegistration[] Default { get; } = [new DpapiKekRegistration(), new TpmKekRegistration()];

    public static IKekProviderRegistration[] Tpm(TpmKekOptions options) => [new TpmKekRegistration(options)];
}
