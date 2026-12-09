using System.Security.Cryptography;
using Bazaar.Contracts.Modules;
using Bazaar.Install.Trust;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Modules.Tests.Install;

/// <summary>A package off the wire can hold nulls whatever the declared types say: the verifier refuses it, it never throws.</summary>
public sealed class ModuleSignatureNullFieldTests
{
    private static readonly DateTimeOffset _now = new(2026, 11, 19, 12, 0, 0, TimeSpan.Zero);

    private static ModulePackage Package() => new(
        "bazaar.sandbox",
        "1.2.3",
        "publisher-1",
        new HashSet<string>(["storage:local"], StringComparer.Ordinal),
        new string('a', 64),
        "chaos-key",
        new HostRequirements(1, ["linux"], ["x64"], []),
        [1, 2, 3]);

    private static EcdsaModuleSignatureVerifier Verifier()
    {
        var store = new InMemoryTrustedKeyStore();
        store.Add(new TrustedModuleKey("chaos-key", "publisher-1", ECDsa.Create(ECCurve.NamedCurves.nistP256), _now.AddYears(-1), _now.AddYears(1)));
        return new EcdsaModuleSignatureVerifier(store, new FakeTimeProvider(_now));
    }

    [Fact]
    public void A_null_permission_set_is_malformed()
    {
        Assert.Equal(ModuleSignatureStatus.Malformed, Verifier().Verify(Package() with { DeclaredPermissions = null! }));
    }

    [Fact]
    public void A_null_signature_is_a_missing_signature()
    {
        Assert.Equal(ModuleSignatureStatus.MissingSignature, Verifier().Verify(Package() with { Signature = null! }));
    }
}
