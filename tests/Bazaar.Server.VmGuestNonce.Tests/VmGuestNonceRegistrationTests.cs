using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.VmTransport;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.VmGuestNonce.Tests;

public class VmGuestNonceRegistrationTests
{
    [Fact]
    public void Ledger_and_verifier_resolve_to_the_same_instance()
    {
        var services = new ServiceCollection().AddLogging().AddBazaarVmGuestNonce();
        using var provider = services.BuildServiceProvider();

        var ledger = provider.GetRequiredService<IGuestNonceLedger>();
        var verifier = provider.GetRequiredService<IGuestNonceVerifier>();

        Assert.Same(ledger, verifier);
    }

    [Fact]
    public void The_started_observer_is_the_guest_link_provisioner_and_is_registered_once()
    {
        var services = new ServiceCollection().AddLogging().AddBazaarVmGuestNonce().AddBazaarVmGuestNonce();
        using var provider = services.BuildServiceProvider();

        var observer = Assert.Single(provider.GetServices<IVmStartedObserver>());

        Assert.IsType<GuestLinkProvisioner>(observer);
    }

    [Fact]
    public void A_store_registered_before_the_call_wins()
    {
        var mine = new InMemoryGuestNonceStore();
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IGuestNonceStore>(mine);
        services.AddBazaarVmGuestNonce();
        using var provider = services.BuildServiceProvider();

        Assert.Same(mine, provider.GetRequiredService<IGuestNonceStore>());
    }

    [Fact]
    public void A_store_registered_after_the_call_wins()
    {
        var mine = new InMemoryGuestNonceStore();
        var services = new ServiceCollection().AddLogging();
        services.AddBazaarVmGuestNonce();
        services.AddSingleton<IGuestNonceStore>(mine);
        using var provider = services.BuildServiceProvider();

        Assert.Same(mine, provider.GetRequiredService<IGuestNonceStore>());
    }

    [Fact]
    public void A_ledger_registered_first_is_the_one_the_verifier_forwards_to()
    {
        var mine = new FakeLedger();
        var services = new ServiceCollection().AddLogging();
        services.AddSingleton<IGuestNonceLedger>(mine);
        services.AddBazaarVmGuestNonce();
        using var provider = services.BuildServiceProvider();

        Assert.Same(mine, provider.GetRequiredService<IGuestNonceVerifier>());
    }

    private sealed class FakeLedger : IGuestNonceLedger
    {
        public ValueTask<IssuedGuestNonce> IssueAsync(Guid vmId, CancellationToken ct) => throw new NotSupportedException();

        public ValueTask<bool> HasPendingAsync(Guid vmId, CancellationToken ct) => ValueTask.FromResult(false);

        public ValueTask RevokeAsync(Guid vmId, CancellationToken ct) => ValueTask.CompletedTask;

        public ValueTask<bool> VerifyAndConsumeAsync(Guid vmId, string presented, CancellationToken ct) => ValueTask.FromResult(false);
    }
}
