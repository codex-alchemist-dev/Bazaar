using System.Collections.Concurrent;
using System.Collections.Immutable;
using Bazaar.Client.Tui.Approvals;
using Bazaar.Client.Tui.Dashboard;
using Bazaar.Server.Security.Approvals;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Client.Tui.Approvals.Tests;

public sealed class StepUpTests
{
    private static readonly TuiStepUpOptions Fast = new(TimeSpan.FromMilliseconds(400), TimeSpan.FromMilliseconds(10));
    private static readonly byte[] Sig = Enumerable.Range(1, 64).Select(i => (byte)i).ToArray();

    private sealed class Store : IApprovalStore
    {
        public ConcurrentDictionary<Guid, ApprovalRequest> Rows { get; } = new();
        public Task InsertAsync(ApprovalRequest request, CancellationToken ct = default) { Rows[request.Id] = request; return Task.CompletedTask; }
        public Task<ApprovalRequest?> GetAsync(Guid id, CancellationToken ct = default) => Task.FromResult(Rows.TryGetValue(id, out var r) ? r : null);
        public Task<bool> TryReplaceAsync(Guid id, ApprovalStatus expected, ApprovalRequest updated, CancellationToken ct = default) =>
            Task.FromResult(Rows.TryGetValue(id, out var r) && r.Status == expected && Rows.TryUpdate(id, updated, r));
    }

    private static ApprovalRequest Pending(Guid id, ApprovalStatus status = ApprovalStatus.Pending, byte[]? sig = null) => new(
        id, "agent", Guid.Empty, "tool", null, new byte[32], "{}", ImmutableArray<Bazaar.Server.Security.Taint.TaintSource>.Empty, status,
        DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(1), Signature: sig);

    private static OpsStepUpRequest Ask(Guid id) => new(Guid.NewGuid(), "approval.approve", id.ToString("D"));

    [Fact]
    public async Task Approve_proof_is_the_device_signature_and_the_decider_accepts_only_it()
    {
        var store = new Store();
        var id = Guid.NewGuid();
        await store.InsertAsync(Pending(id));
        var stepUp = new DeviceStepUp(store, TimeProvider.System, Fast);
        var decider = new DeviceApprovalDecider(store, TimeProvider.System, Fast);

        var pending = stepUp.RequestAsync(Ask(id));
        await Task.Delay(50);
        store.Rows[id] = Pending(id, ApprovalStatus.Approved, Sig);
        var result = await pending;

        Assert.True(result.Granted);
        Assert.Equal(Convert.ToBase64String(Sig), result.Proof);
        Assert.True((await decider.DecideAsync(Guid.NewGuid(), id.ToString("D"), true, result.Proof)).Done);
        Assert.False((await decider.DecideAsync(Guid.NewGuid(), id.ToString("D"), true, Convert.ToBase64String(new byte[64]))).Done);
        Assert.False((await decider.DecideAsync(Guid.NewGuid(), id.ToString("D"), true, null)).Done);
    }

    [Fact]
    public async Task Approve_without_a_device_decision_is_refused_even_with_a_guessed_proof()
    {
        var store = new Store();
        var id = Guid.NewGuid();
        await store.InsertAsync(Pending(id));
        var decider = new DeviceApprovalDecider(store, TimeProvider.System, Fast);

        var result = await decider.DecideAsync(Guid.NewGuid(), id.ToString("D"), true, Convert.ToBase64String(Sig));

        Assert.False(result.Done);
        Assert.Equal(ApprovalStatus.Pending, store.Rows[id].Status);
    }

    [Fact]
    public async Task Step_up_times_out_when_no_device_answers()
    {
        var store = new Store();
        var id = Guid.NewGuid();
        await store.InsertAsync(Pending(id));

        var result = await new DeviceStepUp(store, TimeProvider.System, Fast).RequestAsync(Ask(id));

        Assert.False(result.Granted);
        Assert.Contains("No device answered", result.Reason);
    }

    [Fact]
    public async Task Step_up_is_not_granted_when_the_device_refused_or_the_row_is_missing_or_expired()
    {
        var store = new Store();
        var denied = Guid.NewGuid();
        await store.InsertAsync(Pending(denied, ApprovalStatus.Denied, Sig));
        var expired = Guid.NewGuid();
        await store.InsertAsync(Pending(expired) with { ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(-1) });
        var stepUp = new DeviceStepUp(store, TimeProvider.System, Fast);

        Assert.False((await stepUp.RequestAsync(Ask(denied))).Granted);
        Assert.False((await stepUp.RequestAsync(Ask(expired))).Granted);
        Assert.False((await stepUp.RequestAsync(Ask(Guid.NewGuid()))).Granted);
        Assert.False((await stepUp.RequestAsync(new OpsStepUpRequest(Guid.NewGuid(), "approval.approve", "not-a-guid"))).Granted);
        Assert.False((await stepUp.RequestAsync(new OpsStepUpRequest(Guid.NewGuid(), "other", denied.ToString()))).Granted);
    }

    [Fact]
    public async Task Refuse_reports_the_device_refusal_and_writes_nothing()
    {
        var store = new Store();
        var id = Guid.NewGuid();
        await store.InsertAsync(Pending(id));
        var decider = new DeviceApprovalDecider(store, TimeProvider.System, Fast);

        var waiting = decider.DecideAsync(Guid.NewGuid(), id.ToString("D"), false, null);
        await Task.Delay(50);
        store.Rows[id] = Pending(id, ApprovalStatus.Denied, Sig);

        Assert.True((await waiting).Done);

        var approved = Guid.NewGuid();
        await store.InsertAsync(Pending(approved, ApprovalStatus.Approved, Sig));
        Assert.False((await decider.DecideAsync(Guid.NewGuid(), approved.ToString("D"), false, null)).Done);

        var open = Guid.NewGuid();
        await store.InsertAsync(Pending(open));
        Assert.False((await decider.DecideAsync(Guid.NewGuid(), open.ToString("D"), false, null)).Done);
        Assert.Equal(ApprovalStatus.Pending, store.Rows[open].Status);
    }

    [Theory]
    [InlineData(null, 120)]
    [InlineData("3", 10)]
    [InlineData("9000", 600)]
    [InlineData("45", 45)]
    [InlineData("junk", 120)]
    public void Wait_setting_defaults_and_clamps(string? value, int expected)
    {
        var config = new ConfigurationBuilder().AddInMemoryCollection(value is null ? [] : new Dictionary<string, string?> { ["Bazaar:Tui:StepUp:WaitSeconds"] = value }).Build();
        Assert.Equal(TimeSpan.FromSeconds(expected), TuiStepUpOptions.From(config).Wait);
    }
}
