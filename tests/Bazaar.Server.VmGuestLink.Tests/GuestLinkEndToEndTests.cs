using System.Security.Cryptography;
using Bazaar.Guest.Agent;
using Bazaar.Server.VmGuestNonce;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.VmTransport;
using Microsoft.Extensions.Logging.Abstractions;

namespace Bazaar.Server.VmGuestLink.Tests;

/// <summary>
/// The guest link end to end (doc 16 "Guest nonce"): the lifecycle's start notice makes the provisioner issue and deliver a nonce, a real guest
/// agent presents it over the loopback transport, the opener opens the channel, and a file write goes through it. A wrong, reused or
/// expired nonce is refused.
/// </summary>
public sealed class GuestLinkEndToEndTests : IAsyncDisposable
{
    private const string _backendRef = "bazaar-aaaaaaaa000000000000000000000001";
    private static readonly Guid _vm = Guid.Parse("aaaaaaaa-0000-0000-0000-000000000001");
    private static readonly Guid _agent = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly TimeSpan _bound = TimeSpan.FromSeconds(20);

    private readonly CancellationToken _ct = TestContext.Current.CancellationToken;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "bazaar-link-" + Guid.NewGuid().ToString("N"));
    private readonly LoopbackListener _listener = new();
    private readonly GuestNonceLedger _ledger;
    private readonly CapturingDelivery _delivery = new();
    private readonly GuestLinkProvisioner _provisioner;
    private readonly GuestChannelRegistry _registry = new();
    private readonly Lookup _lookup = new();
    private readonly List<Task> _agents = [];
    private readonly List<LoopbackGuestEnd> _ends = [];
    private GuestChannelOpener? _opener;

    public GuestLinkEndToEndTests()
    {
        Directory.CreateDirectory(_root);
        _ledger = new GuestNonceLedger(new InMemoryGuestNonceStore(), new GuestNonceOptions(), TimeProvider.System);
        _provisioner = new GuestLinkProvisioner(_ledger, [_delivery], NullLogger<GuestLinkProvisioner>.Instance);
    }

    public async ValueTask DisposeAsync()
    {
        if (_opener is not null)
        {
            await _opener.StopAsync(CancellationToken.None);
            _opener.Dispose();
        }

        foreach (var end in _ends)
        {
            await end.ToHost.DisposeAsync();
            await end.FromHost.DisposeAsync();
        }

        await _listener.DisposeAsync();
        try
        {
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException)
        {
            // Best effort.
        }
    }

    private static VmStartContext Context() => new(_vm, _agent, _backendRef, "test", VmGuestOs.Linux);

    private void StartAgent(string nonce, string? vmId = null)
    {
        var end = _listener.Connect(_backendRef);
        _ends.Add(end);
        var agent = new GuestAgent(
            new GuestAgentOptions { VmId = vmId ?? _vm.ToString("D"), Nonce = nonce, AllowedRoots = [_root], HeartbeatInterval = TimeSpan.FromHours(1) },
            new StreamGuestTransport(end.FromHost, end.ToHost),
            null);
        _agents.Add(Task.Run(() => agent.RunAsync(CancellationToken.None)));
    }

    private GuestChannelOpener NewOpener()
    {
        _lookup.Vms[_agent] = [new Bazaar.Server.VmTransport.AgentVmInfo(_vm, GuestOs.Linux, _backendRef, false)];
        var targets = new LedgerTargets(_ledger);
        var factory = new GuestChannelFactory(new GuestChannelOptions { HelloTimeout = TimeSpan.FromSeconds(10) }, TimeProvider.System);
        _opener = new GuestChannelOpener(
            targets, factory, _listener, new GuestChannelRegistrar(_registry, _lookup), _registry,
            new GuestChannelOpenerOptions { Jitter = 0, AttemptTimeout = TimeSpan.FromMinutes(5) }, TimeProvider.System, NullLogger<GuestChannelOpener>.Instance);
        return _opener;
    }

    private async Task<IGuestChannel?> WaitForChannelAsync(GuestChannelOpener opener)
    {
        var directory = new GuestChannelDirectory(_registry, _lookup);
        var deadline = DateTime.UtcNow + _bound;
        while (DateTime.UtcNow < deadline)
        {
            await opener.PollOnceAsync(_ct);
            if (await directory.TryGetByVmAsync(_vm, _ct) is { } channel)
            {
                return channel;
            }

            await Task.Delay(20, _ct);
        }

        return null;
    }

    [Fact]
    public async Task A_started_vm_gets_a_nonce_the_guest_presents_and_a_file_write_goes_through_the_channel()
    {
        await _provisioner.OnStartedAsync(Context(), _ct);
        var nonce = Assert.Single(_delivery.Delivered);
        Assert.True(await _ledger.HasPendingAsync(_vm, _ct));

        var opener = NewOpener();

        // The listener drops a connection that arrives while no attempt is waiting, so the opener waits first and the guest dials after.
        await opener.PollOnceAsync(_ct);
        await Task.Delay(300, _ct);
        StartAgent(nonce);
        var channel = await WaitForChannelAsync(opener);
        Assert.NotNull(channel);

        var content = "hello guest"u8.ToArray();
        var path = Path.Combine(_root, "written.txt");
        await channel.PutFileAsync(path, new MemoryStream(content), Convert.ToHexStringLower(SHA256.HashData(content)), _ct).WaitAsync(_bound, _ct);
        Assert.Equal(content, await File.ReadAllBytesAsync(path, _ct));

        // The nonce was used up by that Hello.
        Assert.False(await _ledger.HasPendingAsync(_vm, _ct));
        Assert.False(await _ledger.VerifyAndConsumeAsync(_vm, nonce, _ct));
    }

    [Fact]
    public async Task A_guest_with_the_wrong_nonce_gets_no_channel_and_the_real_nonce_still_works()
    {
        await _provisioner.OnStartedAsync(Context(), _ct);
        var nonce = Assert.Single(_delivery.Delivered);
        var opener = NewOpener();

        await opener.PollOnceAsync(_ct);
        await Task.Delay(300, _ct);
        StartAgent("not-the-nonce");
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(2);
        while (DateTime.UtcNow < deadline)
        {
            await opener.PollOnceAsync(_ct);
            Assert.Null(await new GuestChannelDirectory(_registry, _lookup).TryGetByVmAsync(_vm, _ct));
            await Task.Delay(50, _ct);
        }

        Assert.True(await _ledger.HasPendingAsync(_vm, _ct));
        Assert.True(await _ledger.VerifyAndConsumeAsync(_vm, nonce, _ct));
    }

    [Fact]
    public async Task A_reused_nonce_is_refused_by_the_channel_handshake()
    {
        await _provisioner.OnStartedAsync(Context(), _ct);
        var nonce = Assert.Single(_delivery.Delivered);
        Assert.True(await _ledger.VerifyAndConsumeAsync(_vm, nonce, _ct));

        var accept = _listener.AcceptAsync(_backendRef, _ct).AsTask();
        var end = _listener.Connect(_backendRef);
        _ends.Add(end);
        await Bazaar.Contracts.Vms.GuestFrameCodec.WriteAsync(
            end.ToHost, new Bazaar.Contracts.Vms.Hello("test", _vm.ToString("D"), nonce, Bazaar.Contracts.Vms.GuestFrameCodec.Version), _ct);
        var connection = await accept.WaitAsync(_bound, _ct);
        await Assert.ThrowsAsync<GuestHandshakeException>(() =>
            GuestChannel.OpenAsync(connection, new GuestHandshake(_vm.ToString("D"), string.Empty, _ledger), ct: _ct));
    }

    [Fact]
    public async Task An_expired_nonce_is_refused()
    {
        var time = new ManualTime();
        var ledger = new GuestNonceLedger(new InMemoryGuestNonceStore(), new GuestNonceOptions { Lifetime = TimeSpan.FromMinutes(1) }, time);
        var issued = await ledger.IssueAsync(_vm, _ct);
        time.Advance(TimeSpan.FromMinutes(2));
        Assert.False(await ledger.HasPendingAsync(_vm, _ct));
        Assert.False(await ledger.VerifyAndConsumeAsync(_vm, issued.Value, _ct));
    }

    [Fact]
    public async Task A_backend_without_a_delivery_gets_no_nonce_and_so_no_channel()
    {
        var other = new VmStartContext(_vm, _agent, _backendRef, "kvm-without-delivery", VmGuestOs.Linux);
        await _provisioner.OnStartedAsync(other, _ct);
        Assert.Empty(_delivery.Delivered);
        Assert.False(await _ledger.HasPendingAsync(_vm, _ct));
    }

    private sealed class CapturingDelivery : IGuestNonceDelivery
    {
        public List<string> Delivered { get; } = [];

        public string BackendKey => "test";

        public Task DeliverAsync(VmStartContext vm, string nonce, CancellationToken ct)
        {
            Delivered.Add(nonce);
            return Task.CompletedTask;
        }
    }

    private sealed class Lookup : IAgentVmLookup
    {
        public Dictionary<Guid, List<Bazaar.Server.VmTransport.AgentVmInfo>> Vms { get; } = [];

        public ValueTask<IReadOnlyList<Bazaar.Server.VmTransport.AgentVmInfo>> ListAsync(Guid agentId, CancellationToken ct) =>
            ValueTask.FromResult<IReadOnlyList<Bazaar.Server.VmTransport.AgentVmInfo>>(Vms.TryGetValue(agentId, out var list) ? [.. list] : []);
    }

    /// <summary>The host's rule in miniature: the VM is a target while the ledger holds a live nonce, and the ledger is the verifier.</summary>
    private sealed class LedgerTargets(IGuestNonceLedger ledger) : IGuestOpenTargets
    {
        public async ValueTask<IReadOnlyList<GuestOpenTarget>> ListRunningAsync(CancellationToken ct) =>
            [await TargetAsync(ct).ConfigureAwait(false)];

        public async ValueTask<GuestOpenTarget?> GetAsync(Guid vmId, CancellationToken ct) =>
            vmId == _vm ? await TargetAsync(ct).ConfigureAwait(false) : null;

        private async Task<GuestOpenTarget> TargetAsync(CancellationToken ct) =>
            new(_vm, _agent.ToString("D"), _backendRef, GuestOs.Linux, string.Empty, ledger, "test", Openable: await ledger.HasPendingAsync(_vm, ct).ConfigureAwait(false));
    }

    private sealed class ManualTime : TimeProvider
    {
        private DateTimeOffset _now = new(2026, 11, 30, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }
}
