using Bazaar.Approvals;
using Bazaar.Roles.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Roles.Tests;

/// <summary>Gate selection (doc 48 section 4): the owner-signed gate is the one composed when a verifier exists, deny-all otherwise.</summary>
public sealed class RolesRegistrationTests
{
    private sealed class Verifier : IOwnerSignatureVerifier
    {
        public Task<OwnerSignatureVerdict> VerifyAsync(OwnerPayload payload, byte[] signature, DateTimeOffset now, CancellationToken cancellationToken) =>
            Task.FromResult(OwnerSignatureVerdict.Valid);
    }

    [Fact]
    public void With_a_signature_verifier_the_owner_signed_gate_is_resolved()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IOwnerSignatureVerifier>(new Verifier());
        services.AddBazaarRoles();
        using var sp = services.BuildServiceProvider();

        Assert.IsType<OwnerSignedWideningGate>(sp.GetRequiredService<IGrantWideningGate>());
    }

    [Fact]
    public void Without_a_signature_verifier_the_gate_denies_everything()
    {
        var services = new ServiceCollection();
        services.AddBazaarRoles();
        using var sp = services.BuildServiceProvider();

        Assert.IsType<DenyAllWideningGate>(sp.GetRequiredService<IGrantWideningGate>());
    }

    [Fact]
    public void A_gate_registered_by_the_host_first_is_kept()
    {
        var services = new ServiceCollection();
        var custom = new DenyAllWideningGate();
        services.AddSingleton<IGrantWideningGate>(custom);
        services.AddSingleton<IOwnerSignatureVerifier>(new Verifier());
        services.AddBazaarRoles();
        using var sp = services.BuildServiceProvider();

        Assert.Same(custom, sp.GetRequiredService<IGrantWideningGate>());
    }
}
