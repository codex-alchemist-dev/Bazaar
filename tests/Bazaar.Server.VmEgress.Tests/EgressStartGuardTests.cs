using System.Net;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Vms.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.VmEgress.Tests;

public class EgressStartGuardTests
{
    private static readonly Guid _agentId = new("6f1c2a3b-4d5e-4f60-8a7b-9c0d1e2f3a4b");
    private const string _secretDetail = "nonce=super-secret-value C:\\bazaar\\keys";

    private sealed class FakePolicy : IEgressPolicy
    {
        public EgressApplyResult Result { get; set; } = new(EgressApplyOutcome.Applied);

        public Exception? Throw { get; set; }

        public List<(string Agent, IPAddress Address, int Port)> Initialised { get; } = [];

        public Task<EgressApplyResult> InitialiseAsync(string agentId, IPAddress proxyAddress, int proxyPort, CancellationToken ct = default)
        {
            Initialised.Add((agentId, proxyAddress, proxyPort));
            if (Throw is not null)
            {
                throw Throw;
            }

            ct.ThrowIfCancellationRequested();
            return Task.FromResult(Result);
        }

        public Task<EgressApplyResult> ApplyAsync(string agentId, EgressRules rules, CancellationToken ct = default) => throw new NotSupportedException();

        public Task BlockAllAsync(string agentId, CancellationToken ct = default) => throw new NotSupportedException();

        public Task<EgressApplyResult> ReleaseBlockAsync(string agentId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class FakeIsolation(string key, Func<VmStartContext, ValueTask<bool>> answer) : IVmNetworkIsolation
    {
        public string BackendKey { get; } = key;

        public List<VmStartContext> Asked { get; } = [];

        public ValueTask<bool> IsIsolatedByConstructionAsync(VmStartContext vm, CancellationToken ct)
        {
            Asked.Add(vm);
            return answer(vm);
        }
    }

    private sealed class OtherStartGuard : IVmStartGuard
    {
        public ValueTask<string?> CheckAsync(VmStartContext vm, CancellationToken ct) => ValueTask.FromResult<string?>("other module refused");
    }

    private static VmEgressOptions Options(string? proxy = "10.0.0.5", int port = 8443) => new() { ProxyAddress = proxy, ProxyPort = port };

    private static VmStartContext Vm(string? backend = "hyperv") => new(Guid.NewGuid(), _agentId, "bazaar-0123", backend, VmGuestOs.Linux);

    private static EgressStartGuard Guard(FakePolicy policy, VmEgressOptions? options = null, params IVmNetworkIsolation[] isolation) =>
        new(policy, options ?? Options(), isolation);

    [Fact]
    public async Task Isolated_backend_is_allowed_and_the_policy_is_not_called()
    {
        var policy = new FakePolicy();
        var isolation = new FakeIsolation("hyperv", _ => ValueTask.FromResult(true));
        var guard = Guard(policy, Options(proxy: null), isolation);

        var reason = await guard.CheckAsync(Vm("hyperv"), TestContext.Current.CancellationToken);

        Assert.Null(reason);
        Assert.Single(isolation.Asked);
        Assert.Empty(policy.Initialised);
    }

    [Fact]
    public async Task Isolation_that_says_no_falls_through_to_the_policy()
    {
        var policy = new FakePolicy();
        var isolation = new FakeIsolation("hyperv", _ => ValueTask.FromResult(false));
        var guard = Guard(policy, null, isolation);

        var reason = await guard.CheckAsync(Vm("hyperv"), TestContext.Current.CancellationToken);

        Assert.Null(reason);
        Assert.Single(policy.Initialised);
    }

    [Fact]
    public async Task Isolation_for_another_backend_key_is_not_consulted()
    {
        var policy = new FakePolicy();
        var isolation = new FakeIsolation("kvm", _ => ValueTask.FromResult(true));
        var guard = Guard(policy, null, isolation);

        var reason = await guard.CheckAsync(Vm("hyperv"), TestContext.Current.CancellationToken);

        Assert.Null(reason);
        Assert.Empty(isolation.Asked);
        Assert.Single(policy.Initialised);
    }

    [Fact]
    public async Task Legacy_row_without_a_backend_goes_to_the_policy()
    {
        var policy = new FakePolicy();
        var isolation = new FakeIsolation("hyperv", _ => ValueTask.FromResult(true));
        var guard = Guard(policy, null, isolation);

        await guard.CheckAsync(Vm(backend: null), TestContext.Current.CancellationToken);

        Assert.Empty(isolation.Asked);
        Assert.Single(policy.Initialised);
    }

    [Fact]
    public async Task Throwing_isolation_provider_refuses_without_calling_the_policy()
    {
        var policy = new FakePolicy();
        var isolation = new FakeIsolation("hyperv", _ => throw new InvalidOperationException(_secretDetail));
        var guard = Guard(policy, null, isolation);

        var reason = await guard.CheckAsync(Vm("hyperv"), TestContext.Current.CancellationToken);

        Assert.Equal("Network isolation could not be confirmed for this VM (InvalidOperationException).", reason);
        Assert.DoesNotContain("secret", reason, StringComparison.OrdinalIgnoreCase);
        Assert.Empty(policy.Initialised);
    }

    [Fact]
    public void Two_isolation_providers_for_one_backend_key_are_refused_at_construction()
    {
        var policy = new FakePolicy();
        var first = new FakeIsolation("hyperv", _ => ValueTask.FromResult(true));
        var second = new FakeIsolation("hyperv", _ => ValueTask.FromResult(true));

        var ex = Assert.Throws<InvalidOperationException>(() => Guard(policy, null, first, second));

        Assert.Contains("hyperv", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Missing_proxy_address_refuses_and_does_not_call_the_policy()
    {
        var policy = new FakePolicy();
        var guard = Guard(policy, Options(proxy: null));

        var reason = await guard.CheckAsync(Vm(), TestContext.Current.CancellationToken);

        Assert.Equal("No egress proxy address is configured, so egress cannot be enforced for this VM.", reason);
        Assert.Empty(policy.Initialised);
    }

    [Fact]
    public async Task Applied_policy_allows_and_is_called_with_the_agent_address_and_port()
    {
        var policy = new FakePolicy();
        var guard = Guard(policy, Options("10.0.0.5", 8443));
        var vm = Vm();

        var reason = await guard.CheckAsync(vm, TestContext.Current.CancellationToken);

        Assert.Null(reason);
        var call = Assert.Single(policy.Initialised);
        Assert.Equal(_agentId.ToString("D"), call.Agent);
        Assert.Equal(IPAddress.Parse("10.0.0.5"), call.Address);
        Assert.Equal(8443, call.Port);
    }

    [Theory]
    [InlineData(EgressApplyOutcome.ApprovalPending, "Egress for this VM waits for the owner to approve its destinations.")]
    [InlineData(EgressApplyOutcome.ApprovalDenied, "The owner did not approve the egress destinations for this VM.")]
    [InlineData(EgressApplyOutcome.Blocked, "Egress is blocked for this agent (kill switch).")]
    [InlineData(EgressApplyOutcome.Invalid, "The egress rules for this VM are invalid, so egress cannot be enforced.")]
    public async Task Every_non_applied_outcome_refuses_with_its_fixed_reason(EgressApplyOutcome outcome, string expected)
    {
        var policy = new FakePolicy { Result = new EgressApplyResult(outcome, "detail that must not be shown") };
        var guard = Guard(policy);

        var reason = await guard.CheckAsync(Vm(), TestContext.Current.CancellationToken);

        Assert.Equal(expected, reason);
    }

    [Fact]
    public async Task Policy_exception_refuses_with_the_type_name_and_never_the_message()
    {
        var policy = new FakePolicy { Throw = new InvalidOperationException(_secretDetail) };
        var guard = Guard(policy);

        var reason = await guard.CheckAsync(Vm(), TestContext.Current.CancellationToken);

        Assert.Equal("Egress could not be enforced for this VM (InvalidOperationException).", reason);
        Assert.DoesNotContain("super-secret", reason, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Lifecycle_style_caller_gets_a_refusal_not_an_exception_when_the_policy_throws()
    {
        var policy = new FakePolicy { Throw = new IOException(_secretDetail) };
        var guard = Guard(policy);

        // The lifecycle service only stops a start on a non-null reason and never catches a throw from the guard. So the policy failure
        // must come back as the reason, and the call itself must complete.
        var thrown = await Record.ExceptionAsync(async () => await guard.CheckAsync(Vm(), TestContext.Current.CancellationToken).AsTask());

        Assert.Null(thrown);
        var reason = await guard.CheckAsync(Vm(), TestContext.Current.CancellationToken);
        Assert.Equal("Egress could not be enforced for this VM (IOException).", reason);
    }

    [Fact]
    public async Task Cancellation_propagates_instead_of_refusing()
    {
        var policy = new FakePolicy();
        var guard = Guard(policy);
        using var cts = new CancellationTokenSource();
        await cts.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await guard.CheckAsync(Vm(), cts.Token).AsTask());
    }

    [Fact]
    public async Task Operation_cancelled_without_the_caller_cancelling_is_a_refusal()
    {
        var policy = new FakePolicy { Throw = new OperationCanceledException("inner timeout") };
        var guard = Guard(policy);

        var reason = await guard.CheckAsync(Vm(), TestContext.Current.CancellationToken);

        Assert.Equal("Egress could not be enforced for this VM (OperationCanceledException).", reason);
    }

    [Theory]
    [InlineData("not-an-address")]
    [InlineData("0.0.0.0")]
    [InlineData("224.0.0.1")]
    [InlineData("ff02::1")]
    public void Options_reject_an_unusable_proxy_address(string address)
    {
        Assert.Throws<ArgumentException>(() => Options(address).Validate());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(65536)]
    public void Options_reject_a_proxy_port_out_of_range(int port)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => Options(port: port).Validate());
    }

    [Fact]
    public void Options_accept_no_proxy_address_and_the_free_port_default()
    {
        var options = new VmEgressOptions();

        options.Validate();

        Assert.Null(options.ProxyAddress);
        Assert.Equal(0, options.ProxyPort);
    }

    [Fact]
    public void Builder_carries_the_proxy_address_and_port_into_the_options()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAuditLog>(new CapturingAuditLog());
        services.AddBazaarVmEgress(b =>
        {
            b.ProxyAddress = "10.0.0.5";
            b.ProxyPort = 9000;
        });

        using var provider = services.BuildServiceProvider();
        var options = provider.GetRequiredService<VmEgressOptions>();

        Assert.Equal("10.0.0.5", options.ProxyAddress);
        Assert.Equal(9000, options.ProxyPort);
    }

    [Fact]
    public async Task A_guard_registered_by_another_module_is_kept_beside_the_egress_guard()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAuditLog>(new CapturingAuditLog());
        services.AddSingleton<IVmStartGuard, OtherStartGuard>();
        services.AddBazaarVmEgress(b => b.ProxyAddress = "127.0.0.1");

        await using var provider = services.BuildServiceProvider();
        var guards = provider.GetServices<IVmStartGuard>().ToList();

        Assert.Equal(2, guards.Count);
        Assert.Contains(guards, g => g is EgressStartGuard);
    }

    [Fact]
    public async Task Default_enforcer_refuses_the_start_and_names_no_secret()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IAuditLog>(new CapturingAuditLog());
        services.AddSingleton<IEgressAllowlistStore>(new InMemoryEgressAllowlistStore());
        services.AddBazaarVmEgress(b => b.ProxyAddress = "127.0.0.1");

        await using var provider = services.BuildServiceProvider();
        var guard = provider.GetRequiredService<IVmStartGuard>();

        var reason = await guard.CheckAsync(Vm(), TestContext.Current.CancellationToken);

        Assert.Equal("Egress could not be enforced for this VM (InvalidOperationException).", reason);
    }

    [Fact]
    public async Task Default_store_with_no_database_refuses_the_start_even_with_a_working_enforcer()
    {
        var enforcer = new RecordingEgressEnforcer();
        var services = new ServiceCollection();
        services.AddSingleton<IAuditLog>(new CapturingAuditLog());
        services.AddSingleton<IEgressEnforcer>(enforcer);
        services.AddBazaarVmEgress(b => b.ProxyAddress = "127.0.0.1");

        await using var provider = services.BuildServiceProvider();
        var guard = provider.GetRequiredService<IVmStartGuard>();

        var reason = await guard.CheckAsync(Vm(), TestContext.Current.CancellationToken);

        Assert.NotNull(reason);
        Assert.Empty(enforcer.Calls);
    }

    [Fact]
    public async Task Recording_enforcer_lets_the_start_through_with_the_bound_proxy()
    {
        var enforcer = new RecordingEgressEnforcer();
        var services = new ServiceCollection();
        services.AddSingleton<IAuditLog>(new CapturingAuditLog());
        services.AddSingleton<IEgressEnforcer>(enforcer);
        services.AddSingleton<IEgressAllowlistStore>(new InMemoryEgressAllowlistStore());
        services.AddBazaarVmEgress(b => b.ProxyAddress = "127.0.0.1");

        await using var provider = services.BuildServiceProvider();
        var guard = provider.GetRequiredService<IVmStartGuard>();
        var agent = _agentId.ToString("D");

        var reason = await guard.CheckAsync(Vm(), TestContext.Current.CancellationToken);

        Assert.Null(reason);
        Assert.Equal($"apply:{agent}", Assert.Single(enforcer.Calls));
        var applied = enforcer.AppliedFor(agent)!;
        Assert.Equal(IPAddress.Loopback, applied.ProxyAddress);
        Assert.NotEqual(0, applied.ProxyPort);
    }
}
