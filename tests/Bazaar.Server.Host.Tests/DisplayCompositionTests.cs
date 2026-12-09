using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents.Turns.Tools;
using Bazaar.Server.BrowserPool;
using Bazaar.Server.BrowserPool.Abstractions;
using Bazaar.Server.BrowserPool.Audit;
using Bazaar.Server.BrowserPool.Egress;
using Bazaar.Server.BrowserPool.Gate;
using Bazaar.Server.BrowserPool.Linux;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Security.Credentials;
using Bazaar.Server.Security.KillSwitch;
using Bazaar.Server.Security.Policy;
using Bazaar.Server.Security.Taint;
using Bazaar.Server.VmDensity;
using Bazaar.Server.VmDensity.Abstractions;
using Bazaar.Server.VmDensity.Vms;
using Bazaar.Server.VmDisplay.Abstractions;
using Bazaar.Server.VmDisplay.AgentTools;
using Bazaar.Server.VmDisplay.AgentTools.Vms;
using Bazaar.Server.VmDisplay.Audit;
using Bazaar.Server.VmDisplay.Gate;
using Bazaar.Server.VmDisplay.GuestChannel;
using Bazaar.Server.VmDisplay.HyperV;
using Bazaar.Server.VmDisplay.Kvm;
using Bazaar.Server.VmEgress;
using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.VmTransport;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// The host loads the display, density and browser pool components (docs/design/59, work package 3). Every port the host does not
/// supply keeps the module's fail-closed default, and these tests prove that through the resolved services, not only through options.
/// </summary>
public sealed class DisplayCompositionTests
{
    private static readonly string[] _componentIds =
    [
        "vm-display", "vm-display-gate", "vm-display-guest-channel", "vm-display-audit", "vm-display-agent-tools", "vm-display-agent-targets", "vm-display-hyperv", "vm-display-kvm",
        "vm-density", "vm-density-vms", "browser-pool", "browser-pool-display", "browser-pool-linux-host", "browser-pool-image",
        "browser-pool-gate", "browser-pool-audit", "browser-pool-egress",
    ];

    private static readonly DisplayTarget _target = new("agent-one", Guid.NewGuid(), DisplayGuestOs.Linux, "vm-one");

    [Fact]
    public void Every_display_density_and_pool_component_is_listed_once_and_after_its_dependencies()
    {
        var manifests = HostComponents.All.Select(c => c.Manifest).ToList();
        foreach (var id in _componentIds)
        {
            Assert.Single(manifests, m => m.Id == id);
        }

        var ordered = ComponentGraph.Order(manifests).Select(m => m.Id).ToList();
        foreach (var manifest in manifests.Where(m => _componentIds.Contains(m.Id)))
        {
            foreach (var dependency in manifest.DependsOn)
            {
                Assert.True(ordered.IndexOf(dependency) < ordered.IndexOf(manifest.Id), $"{dependency} must come before {manifest.Id}.");
            }
        }

        // The listed order is the registration order, so the dependency also comes first in the list itself.
        var listed = manifests.Select(m => m.Id).ToList();
        Assert.True(listed.IndexOf("vm-display") < listed.IndexOf("vm-display-gate"));
        Assert.True(listed.IndexOf("vm-display") < listed.IndexOf("vm-display-audit"));
        Assert.True(listed.IndexOf("vm-display") < listed.IndexOf("vm-display-guest-channel"));
        Assert.True(listed.IndexOf("vm-display-agent-tools") < listed.IndexOf("vm-display-agent-targets"));
        Assert.True(listed.IndexOf("browser-pool") < listed.IndexOf("browser-pool-display"));
        Assert.True(listed.IndexOf("browser-pool") < listed.IndexOf("browser-pool-linux-host"));
        Assert.True(listed.IndexOf("browser-pool") < listed.IndexOf("browser-pool-image"));
        Assert.True(listed.IndexOf("browser-pool") < listed.IndexOf("browser-pool-egress"));
        Assert.True(listed.IndexOf("browser-pool-gate") < listed.IndexOf("browser-pool-egress"));
        Assert.True(listed.IndexOf("browser-pool-audit") < listed.IndexOf("browser-pool-egress"));
    }

    [Fact]
    public void The_agent_targets_register_before_the_screen_tools_because_the_tools_decide_what_to_offer_while_registering()
    {
        // Soft edges never set start order and there is no hard edge between the two, so the kernel starts them in id order. If this
        // fails, the tools component would run first, find no IAgentDisplayTargets, and offer nothing even when the adapter is enabled.
        var ordered = ComponentGraph.Order(HostComponents.All.Select(c => c.Manifest)).Select(m => m.Id).ToList();

        Assert.True(ordered.IndexOf("vm-display-agent-targets") < ordered.IndexOf("vm-display-agent-tools"));
        Assert.True(ordered.IndexOf("vm-display") < ordered.IndexOf("vm-display-agent-tools"));
        Assert.Empty(VmAgentDisplayTargetsComponent.ManifestDefinition.DependsOn);
        Assert.Contains("vm-display-agent-targets", VmDisplayAgentToolsComponent.ManifestDefinition.Soft);
    }

    [Fact]
    public async Task With_default_configuration_the_real_gate_has_every_reader_and_refuses_while_the_stop_state_cannot_be_read()
    {
        using var host = BuildHost();
        var display = host.Services.GetRequiredService<IGuestDisplay>();

        // The gate is the real one, not the display module's unconfigured default.
        Assert.IsType<SecurityDisplayGate>(host.Services.GetRequiredService<IDisplayGate>());
        // The host registers all three security readers. This test host has no database, so the kill switch state is never
        // loaded, which counts as frozen, and the gate refuses. With a live database the gate decides per call (frozen, tainted, leased credential).
        Assert.NotNull(host.Services.GetService<IKillSwitchReader>());
        Assert.NotNull(host.Services.GetService<IAgentSessionTaintReader>());
        Assert.NotNull(host.Services.GetService<ILeasedCredentialMatcher>());

        var capture = await Assert.ThrowsAsync<DisplayException>(() => display.CaptureAsync(new CaptureRequest(_target), CancellationToken.None));
        Assert.Equal(DisplayFailure.Refused, capture.Failure);
        Assert.Equal("Display capture refused: agent is frozen.", capture.Message);

        var batch = new InputBatch(_target, [new KeyStroke("Enter")]);
        var input = await Assert.ThrowsAsync<DisplayException>(() => display.SendInputAsync(batch, CancellationToken.None));
        Assert.Equal(DisplayFailure.Refused, input.Failure);
        Assert.Equal("Display input refused: agent is frozen.", input.Message);

        // Nothing is known about any display size until a capture succeeds.
        Assert.Null(host.Services.GetRequiredService<IDisplayNativeSizeReader>().TryGetNativeSize(_target));
        // The audit sink is the audit log's, not the module's no-op sink.
        Assert.IsType<AuditLogDisplayAuditSink>(host.Services.GetRequiredService<IDisplayAuditSink>());
    }

    [Fact]
    public async Task The_gate_can_be_switched_off_by_configuration_and_then_refuses_everything()
    {
        using var host = BuildHost(
            new Dictionary<string, string?> { ["Bazaar:VmDisplayGate:Enabled"] = "false" },
            services => services.AddSingleton<ILeasedCredentialMatcher>(new InMemoryLeasedCredentialMatcher()));
        var display = host.Services.GetRequiredService<IGuestDisplay>();

        var capture = await Assert.ThrowsAsync<DisplayException>(() => display.CaptureAsync(new CaptureRequest(_target), CancellationToken.None));

        Assert.Equal(DisplayFailure.Refused, capture.Failure);
        Assert.Equal("Display capture refused: display gate not enabled.", capture.Message);
    }

    [Fact]
    public async Task With_every_security_reader_present_the_gate_allows_and_the_call_then_fails_for_lack_of_a_source()
    {
        using var host = BuildHost(services =>
        {
            services.AddSingleton<ILeasedCredentialMatcher>(new InMemoryLeasedCredentialMatcher());
            services.AddSingleton<IKillSwitchReader>(new FixedKillSwitch(frozen: false));
        });
        var display = host.Services.GetRequiredService<IGuestDisplay>();

        var capture = await Assert.ThrowsAsync<DisplayException>(() => display.CaptureAsync(new CaptureRequest(_target), CancellationToken.None));

        // The gate said yes; no source can serve the VM: no hypervisor knows it, the guest source finds no live channel (none is registered
        // yet), and there is no browser session.
        Assert.NotEqual(DisplayFailure.Refused, capture.Failure);
        Assert.NotEqual(DisplayFailure.Disabled, capture.Failure);
    }

    [Fact]
    public async Task The_guest_source_has_an_adapter_and_with_no_live_channel_a_guest_only_capture_and_input_fail_closed()
    {
        using var host = BuildHost(services =>
        {
            services.AddSingleton<ILeasedCredentialMatcher>(new InMemoryLeasedCredentialMatcher());
            services.AddSingleton<IKillSwitchReader>(new FixedKillSwitch(frozen: false));
        });
        var display = host.Services.GetRequiredService<IGuestDisplay>();

        // The host's transport module registers a directory; nothing registers a channel in it yet.
        Assert.NotNull(host.Services.GetService<IGuestChannelDirectory>());
        Assert.Contains(DisplaySourceKind.Guest, display.AvailableSources(_target));
        Assert.DoesNotContain(DisplaySourceKind.Guest, display.AvailableSources(_target with { Os = DisplayGuestOs.Windows }));

        var capture = await Assert.ThrowsAsync<DisplayException>(() => display.CaptureAsync(new CaptureRequest(_target, DisplaySourceKind.Guest), CancellationToken.None));
        Assert.Equal(DisplayFailure.SourceFailed, capture.Failure);
        Assert.Contains("no live guest channel", capture.InnerException?.Message ?? capture.Message, StringComparison.Ordinal);

        var input = await Assert.ThrowsAsync<DisplayException>(() => display.SendInputAsync(new InputBatch(_target, [new KeyStroke("Enter")]), CancellationToken.None));
        Assert.NotEqual(DisplayFailure.Refused, input.Failure);
    }

    [Fact]
    public async Task A_frozen_kill_switch_refuses_capture_and_input_through_the_host_graph()
    {
        using var host = BuildHost(services =>
        {
            services.AddSingleton<ILeasedCredentialMatcher>(new InMemoryLeasedCredentialMatcher());
            services.AddSingleton<IKillSwitchReader>(new FixedKillSwitch(frozen: true));
        });
        var display = host.Services.GetRequiredService<IGuestDisplay>();

        var capture = await Assert.ThrowsAsync<DisplayException>(() => display.CaptureAsync(new CaptureRequest(_target), CancellationToken.None));
        Assert.Equal(DisplayFailure.Refused, capture.Failure);
        Assert.Equal("Display capture refused: agent is frozen.", capture.Message);

        var input = await Assert.ThrowsAsync<DisplayException>(() => display.SendInputAsync(new InputBatch(_target, [new KeyStroke("Enter")]), CancellationToken.None));
        Assert.Equal(DisplayFailure.Refused, input.Failure);
        Assert.Equal("Display input refused: agent is frozen.", input.Message);
    }

    private sealed class FixedKillSwitch(bool frozen) : IKillSwitchReader
    {
        public ValueTask<bool> IsFrozenAsync(string agentId, CancellationToken ct = default) => ValueTask.FromResult(frozen);

        public ValueTask<KillSwitchDecision> EvaluateAsync(string agentId, ToolEffect effect, CancellationToken ct = default) =>
            throw new NotSupportedException();
    }

    [Fact]
    public async Task The_display_module_can_be_switched_off_by_configuration()
    {
        using var host = BuildHost(new Dictionary<string, string?> { ["Bazaar:VmDisplay:Enabled"] = "false" });
        var display = host.Services.GetRequiredService<IGuestDisplay>();

        var capture = await Assert.ThrowsAsync<DisplayException>(() => display.CaptureAsync(new CaptureRequest(_target), CancellationToken.None));
        Assert.Equal(DisplayFailure.Disabled, capture.Failure);
        Assert.Empty(display.AvailableSources(_target));
    }

    [Fact]
    public void Hypervisor_adapters_follow_the_operating_system_the_guest_exec_serves_linux_vm_targets_and_no_browser_driver_serves_one()
    {
        using var host = BuildHost();
        var consoles = host.Services.GetServices<IHypervisorConsole>().Select(c => c.GetType()).ToList();

        Assert.Contains(typeof(HyperVConsole), consoles);
        Assert.Equal(OperatingSystem.IsLinux(), consoles.Contains(typeof(KvmConsole)));
        // The guest channel adapter is the one guest source; it serves a Linux VM target and never a browser session or a Windows guest.
        var guestExec = Assert.IsType<GuestChannelDisplayExec>(Assert.Single(host.Services.GetServices<IDisplayGuestExec>()));
        Assert.True(guestExec.Supports(_target));
        Assert.False(guestExec.Supports(_target with { BrowserSessionId = "no-such-session" }));
        Assert.False(guestExec.Supports(_target with { Os = DisplayGuestOs.Windows }));
        // The pool's page driver exists but serves nothing: no session has a DevTools pipe.
        Assert.All(host.Services.GetServices<IBrowserPageDriver>(), driver => Assert.False(driver.Supports(_target with { BrowserSessionId = "no-such-session" })));
    }

    [Fact]
    public void The_screen_tools_are_not_offered_by_default_because_the_agent_display_targets_are_off()
    {
        using var host = BuildHost();

        Assert.Null(host.Services.GetService<IAgentDisplayTargets>());
        Assert.DoesNotContain(host.Services.GetServices<ToolRegistration>(), t => t.Name is "screen.capture" or "screen.input");
        Assert.DoesNotContain(host.Services.GetServices<ModelToolDefinition>(), t => t.Name is "screen.capture" or "screen.input");
    }

    [Fact]
    public void An_explicit_false_keeps_the_screen_tools_off()
    {
        using var host = BuildHost(new Dictionary<string, string?> { ["Bazaar:VmDisplayAgentTargets:Enabled"] = "false" });

        Assert.Null(host.Services.GetService<IAgentDisplayTargets>());
        Assert.DoesNotContain(host.Services.GetServices<ToolRegistration>(), t => t.Name is "screen.capture" or "screen.input");
    }

    [Fact]
    public async Task Enabling_the_agent_targets_registers_the_screen_tools_and_their_policy_entries_and_a_failed_read_gives_no_target()
    {
        using var host = BuildHost(new Dictionary<string, string?>
        {
            ["Bazaar:VmDisplayAgentTargets:Enabled"] = "true",
            ["Bazaar:VmDisplayAgentTargets:ReadTimeoutSeconds"] = "1",
        });

        var targets = host.Services.GetRequiredService<IAgentDisplayTargets>();
        Assert.IsType<VmAgentDisplayTargets>(targets);
        Assert.Equal(["screen.capture", "screen.input"], host.Services.GetServices<ToolRegistration>().Select(t => t.Name).Where(n => n.StartsWith("screen.", StringComparison.Ordinal)).Order().ToArray());
        Assert.Equal(["screen.capture", "screen.input"], host.Services.GetServices<ModelToolDefinition>().Select(t => t.Name).Where(n => n.StartsWith("screen.", StringComparison.Ordinal)).Order().ToArray());

        // The policy engine knows both tools (doc 15, "Screen tools"), so a call is no longer denied as an unknown tool.
        var capabilities = host.Services.GetRequiredService<CapabilityRegistry>();
        Assert.True(capabilities.TryGet("screen.capture", out var capture));
        Assert.Equal(ToolResultTaint.Hard, capture!.ResultTaint);
        Assert.True(capabilities.TryGet("screen.input", out var input));
        Assert.Equal(ToolTier.AutonomousWithNotice, input!.Tier);

        // The test host has no reachable database, so the VM read fails and the agent has no target.
        Assert.Null(await targets.ResolveAsync(Guid.NewGuid(), AgentDisplayKind.Linux, CancellationToken.None));
        Assert.Null(await targets.ResolveAsync(Guid.NewGuid(), AgentDisplayKind.Windows, CancellationToken.None));
    }

    [Fact]
    public async Task The_density_governor_has_all_its_ports_but_every_vm_counts_as_busy_and_nothing_is_saved_or_stopped()
    {
        using var host = BuildHost();
        var governor = host.Services.GetRequiredService<IDensityGovernor>();

        // The adapter and the default activity reader are registered. No VM backend is configured, so there is no control port behind them.
        Assert.IsType<VmDensityVmAdapter>(host.Services.GetRequiredService<IDensityVmDirectory>());
        Assert.Same(host.Services.GetRequiredService<IDensityVmDirectory>(), host.Services.GetRequiredService<IDensityVmControl>());
        Assert.IsType<UnreadableVmActivityReader>(host.Services.GetRequiredService<IVmActivityReader>());
        Assert.Null(host.Services.GetService<IVmControl>());
        // The memory probe exists on Windows and Linux, so the governor is active there.
        Assert.Equal(OperatingSystem.IsLinux() || OperatingSystem.IsWindows(), Assert.IsType<DensityGovernor>(governor).IsActive);

        // The save path is closed: with no control port the adapter refuses to save anything.
        await Assert.ThrowsAsync<InvalidOperationException>(() => host.Services.GetRequiredService<IDensityVmControl>().SaveAsync(Guid.NewGuid(), CancellationToken.None));

        // Nothing in the host calls the governor; a caller that did would still be admitted, because the unreachable database fails the VM listing.
        await using var ticket = await governor.AdmitAsync(new DensityVm(Guid.NewGuid(), "agent-one", DensityGuestOs.Linux, 2048), CancellationToken.None);
        Assert.Equal(0, governor.Snapshot().Running);
    }

    [Fact]
    public async Task The_browser_pool_resolves_and_refuses_every_session_by_default()
    {
        using var host = BuildHost();
        var pool = host.Services.GetRequiredService<IBrowserPool>();

        var failure = await Assert.ThrowsAsync<BrowserPoolException>(() => pool.OpenAsync(new PoolSessionRequest("agent-one"), CancellationToken.None));

        // Refused either by the agent block or because no placement is configured; both are refusals.
        Assert.True(failure.Failure is PoolFailure.AgentBlocked or PoolFailure.WrongPlacement, failure.Failure.ToString());
        var gate = Assert.IsType<KillSwitchPoolGate>(host.Services.GetRequiredService<IPoolGate>());
        Assert.Same(gate, host.Services.GetRequiredService<IAsyncPoolGate>());
        Assert.IsType<AuditLogPoolAuditSink>(host.Services.GetRequiredService<IPoolAuditSink>());
        Assert.IsType<AllowlistStorePoolEgressPolicy>(host.Services.GetRequiredService<IPoolEgressPolicy>());
        Assert.Empty(pool.Sessions("agent-one"));
    }

    [Fact]
    public async Task The_pool_egress_policy_answers_from_the_egress_store_and_has_no_proxy_for_an_agent_nobody_set_up()
    {
        // The host composes the Postgres allowlist store over its configured database, and the refusing store without one; this test has no
        // database, so it swaps in the in-memory store and checks the policy over the store port.
        using var host = BuildHost(services =>
            services.Replace(ServiceDescriptor.Singleton<IEgressAllowlistStore>(new InMemoryEgressAllowlistStore())));
        var policy = host.Services.GetRequiredService<IPoolEgressPolicy>();

        Assert.IsType<AllowlistStorePoolEgressPolicy>(policy);
        // The store is in memory and empty, and nothing starts a proxy at load.
        Assert.Null(await policy.ResolveAsync("agent-one", CancellationToken.None));

        var store = host.Services.GetRequiredService<IEgressAllowlistStore>();
        await store.SaveAsync("agent-one", new EgressRules([], System.Net.IPAddress.Parse("10.20.0.1"), 3128), CancellationToken.None);
        Assert.Equal(new PoolEgressEndpoint("10.20.0.1", 3128), await policy.ResolveAsync("agent-one", CancellationToken.None));
        Assert.Null(await policy.ResolveAsync("agent-two", CancellationToken.None));
    }

    [Fact]
    public void The_pool_vm_host_and_image_check_load_on_linux_only()
    {
        using var host = BuildHost();
        var vmHost = host.Services.GetRequiredService<IPoolVmHost>();

        if (OperatingSystem.IsLinux())
        {
            Assert.IsType<LinuxPoolVmHost>(vmHost);
            Assert.Single(host.Services.GetServices<IPoolReadinessCheck>());
        }
        else
        {
            Assert.IsType<UnconfiguredPoolVmHost>(vmHost);
            Assert.Empty(host.Services.GetServices<IPoolReadinessCheck>());
        }
    }

    private static IHost BuildHost(Action<IServiceCollection> configureServices) => BuildHost(null, configureServices);

    private static IHost BuildHost(Dictionary<string, string?>? extra = null, Action<IServiceCollection>? configureServices = null)
    {
        // Process-wide and unique to this class: the secrets resolve when a service first needs them, after Build returns.
        const string dbEnv = "BAZAAR_HOST_DISPLAY_TEST_DB";
        const string tokenEnv = "BAZAAR_HOST_DISPLAY_TEST_TOKEN";
        Environment.SetEnvironmentVariable(dbEnv, "Host=localhost;Database=unused");
        Environment.SetEnvironmentVariable(tokenEnv, "dev-secret-for-graph-test");

        var values = new Dictionary<string, string?>
        {
            ["Bazaar:Host:DataVolume:DevOptOut"] = "true",
            ["Bazaar:Host:DataRoot"] = Path.Combine(Path.GetTempPath(), "bazaar-host-display-" + Guid.NewGuid().ToString("N")),
            ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + dbEnv,
            ["Bazaar:DevAuth:Enabled"] = "true",
            ["Bazaar:DevAuth:TokenSecret"] = "env:" + tokenEnv,
        };
        foreach (var (key, value) in extra ?? [])
        {
            values[key] = value;
        }

        var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
        builder.Configuration.AddInMemoryCollection(values);
        builder.Services.AddBazaarHostApplication(builder.Configuration);
        builder.Services.ReplaceKekProviderWithTestKek();
        configureServices?.Invoke(builder.Services);
        return builder.Build();
    }
}
