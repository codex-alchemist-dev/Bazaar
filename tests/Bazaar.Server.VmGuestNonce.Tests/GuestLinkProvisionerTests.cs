using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.VmGuestNonce.Tests;

public class GuestLinkProvisionerTests
{
    private static (GuestNonceLedger Ledger, CapturingLogger<GuestLinkProvisioner> Log, GuestLinkProvisioner Provisioner) Build(params IGuestNonceDelivery[] deliveries)
    {
        var time = new FakeTimeProvider(new DateTimeOffset(2026, 11, 30, 0, 0, 0, TimeSpan.Zero));
        var ledger = new GuestNonceLedger(new InMemoryGuestNonceStore(), new GuestNonceOptions(), time);
        var log = new CapturingLogger<GuestLinkProvisioner>();
        return (ledger, log, new GuestLinkProvisioner(ledger, deliveries, log));
    }

    [Fact]
    public async Task Delivers_once_to_the_matching_backend_and_the_ledger_accepts_that_value()
    {
        var hyperv = new FakeDelivery("hyperv");
        var kvm = new FakeDelivery("kvm");
        var (ledger, _, provisioner) = Build(hyperv, kvm);
        var vmId = Guid.NewGuid();
        var vm = NonceTestData.Context(vmId, "hyperv");

        await provisioner.OnStartedAsync(vm, default);

        var call = Assert.Single(hyperv.Calls);
        Assert.Empty(kvm.Calls);
        Assert.Equal(vm, call.Vm);
        Assert.True(await ledger.VerifyAndConsumeAsync(vmId, call.Nonce, default));
    }

    [Fact]
    public async Task A_backend_with_no_delivery_gets_no_nonce()
    {
        var hyperv = new FakeDelivery("hyperv");
        var (ledger, log, provisioner) = Build(hyperv);
        var vmId = Guid.NewGuid();

        await provisioner.OnStartedAsync(NonceTestData.Context(vmId, "windows-sandbox"), default);

        Assert.Empty(hyperv.Calls);
        Assert.False(await ledger.HasPendingAsync(vmId, default));
        var entry = Assert.Single(log.Entries);
        Assert.Contains(vmId.ToString(), entry.Message);
    }

    [Fact]
    public async Task A_legacy_row_with_no_backend_gets_no_nonce()
    {
        var hyperv = new FakeDelivery("hyperv");
        var (ledger, _, provisioner) = Build(hyperv);
        var vmId = Guid.NewGuid();

        await provisioner.OnStartedAsync(NonceTestData.Context(vmId, null), default);

        Assert.Empty(hyperv.Calls);
        Assert.False(await ledger.HasPendingAsync(vmId, default));
    }

    [Fact]
    public async Task No_deliveries_registered_issues_no_nonce_for_any_backend()
    {
        var (ledger, _, provisioner) = Build();
        var vmId = Guid.NewGuid();

        await provisioner.OnStartedAsync(NonceTestData.Context(vmId, "hyperv"), default);

        Assert.False(await ledger.HasPendingAsync(vmId, default));
    }

    [Fact]
    public async Task A_failing_delivery_revokes_the_nonce_and_logs_only_the_exception_type()
    {
        string? leaked = null;
        var delivery = new FakeDelivery("hyperv", (_, nonce, _) =>
        {
            leaked = nonce;
            throw new InvalidOperationException("disk said: " + nonce);
        });
        var (ledger, log, provisioner) = Build(delivery);
        var vmId = Guid.NewGuid();

        await provisioner.OnStartedAsync(NonceTestData.Context(vmId, "hyperv"), default);

        Assert.NotNull(leaked);
        Assert.False(await ledger.HasPendingAsync(vmId, default));
        Assert.False(await ledger.VerifyAndConsumeAsync(vmId, leaked, default));

        var entry = Assert.Single(log.Entries);
        Assert.Equal(Microsoft.Extensions.Logging.LogLevel.Warning, entry.Level);
        Assert.Contains(vmId.ToString(), entry.Message);
        Assert.Contains(nameof(InvalidOperationException), entry.Message);
        Assert.DoesNotContain(leaked, entry.Message);
        Assert.DoesNotContain("disk said", entry.Message);
    }

    [Fact]
    public async Task A_cancellation_the_caller_did_not_request_is_a_delivery_failure_and_is_not_rethrown()
    {
        var delivery = new FakeDelivery("hyperv", (_, _, _) => throw new OperationCanceledException());
        var (ledger, log, provisioner) = Build(delivery);
        var vmId = Guid.NewGuid();

        await provisioner.OnStartedAsync(NonceTestData.Context(vmId, "hyperv"), default);

        Assert.False(await ledger.HasPendingAsync(vmId, default));
        Assert.Single(log.Entries);
    }

    [Fact]
    public async Task Cancellation_revokes_the_nonce_and_rethrows()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var delivery = new FakeDelivery("hyperv", async (_, _, ct) =>
        {
            entered.SetResult();
            await Task.Delay(Timeout.Infinite, ct);
        });
        var (ledger, log, provisioner) = Build(delivery);
        var vmId = Guid.NewGuid();
        using var cts = new CancellationTokenSource();

        var started = provisioner.OnStartedAsync(NonceTestData.Context(vmId, "hyperv"), cts.Token).AsTask();
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => started);
        Assert.False(await ledger.HasPendingAsync(vmId, default));
        Assert.Empty(log.Entries);
    }

    [Fact]
    public void Two_deliveries_for_one_backend_key_are_refused()
    {
        var time = new FakeTimeProvider();
        var ledger = new GuestNonceLedger(new InMemoryGuestNonceStore(), new GuestNonceOptions(), time);

        var error = Assert.Throws<InvalidOperationException>(() => new GuestLinkProvisioner(
            ledger,
            [new FakeDelivery("hyperv"), new FakeDelivery("hyperv")],
            new CapturingLogger<GuestLinkProvisioner>()));

        Assert.Contains("hyperv", error.Message);
    }
}
