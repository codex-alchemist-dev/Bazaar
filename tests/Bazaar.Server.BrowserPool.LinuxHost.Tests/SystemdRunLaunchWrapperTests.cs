using Bazaar.Server.BrowserPool.Abstractions;
using Cdax.Core;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.BrowserPool.LinuxHost.Tests;

/// <summary>The Linux launch wrapper: the systemd-run argv the neutral pool used to build, and the component that registers it.</summary>
public class SystemdRunLaunchWrapperTests
{
    private static readonly PoolEgressEndpoint _egress = new("10.0.0.1", 3128);

    private static readonly string[] _defaultPrefix =
    [
        "systemd-run", "--scope", "--quiet", "--collect", "-p", "MemoryMax=1024M", "-p", "MemorySwapMax=0", "-p", "CPUQuota=200%", "-p", "TasksMax=512", "--",
    ];

    [Fact]
    public void Default_limits_give_the_same_argv_as_before_the_move()
    {
        var prefix = new SystemdRunLaunchWrapper().ScopePrefix(new PoolLaunchLimits(1024, 200, 512));

        Assert.Equal(_defaultPrefix, prefix);
    }

    [Fact]
    public void Zero_memory_omits_the_memory_properties_but_keeps_the_task_limit()
    {
        var prefix = new SystemdRunLaunchWrapper().ScopePrefix(new PoolLaunchLimits(0, 200, 512));

        Assert.Equal(["systemd-run", "--scope", "--quiet", "--collect", "-p", "CPUQuota=200%", "-p", "TasksMax=512", "--"], prefix);
    }

    [Fact]
    public void Zero_cpu_quota_omits_the_cpu_property_but_keeps_the_others()
    {
        var prefix = new SystemdRunLaunchWrapper().ScopePrefix(new PoolLaunchLimits(1024, 0, 512));

        Assert.Equal(["systemd-run", "--scope", "--quiet", "--collect", "-p", "MemoryMax=1024M", "-p", "MemorySwapMax=0", "-p", "TasksMax=512", "--"], prefix);
    }

    [Fact]
    public void Limits_are_rendered_from_their_values()
    {
        var prefix = new SystemdRunLaunchWrapper().ScopePrefix(new PoolLaunchLimits(2048, 50, 256));

        Assert.Contains("MemoryMax=2048M", prefix);
        Assert.Contains("CPUQuota=50%", prefix);
        Assert.Contains("TasksMax=256", prefix);
    }

    [Fact]
    public void On_linux_the_launch_is_the_old_systemd_argv_followed_by_the_unwrapped_launch()
    {
        var options = new BrowserPoolOptions { DiskMaxMb = 0 };
        var request = new PoolSessionRequest("agent-1");
        var wrapped = PoolCommandLine.Build(options, "sess1", 3, request, _egress, new SystemdRunLaunchWrapper()).Launch;
        var unwrapped = PoolCommandLine.Build(
            new BrowserPoolOptions { DiskMaxMb = 0, UseSystemdRun = false }, "sess1", 3, request, _egress).Launch;

        Assert.Equal([.. _defaultPrefix, .. unwrapped], wrapped);
    }

    [Fact]
    public void The_component_registers_the_wrapper_and_the_host_paths_on_linux()
    {
        var services = new ServiceCollection();
        BrowserPoolLinuxHostComponent.AddServices(services, new ConfigurationBuilder().Build(), isLinux: true);

        using ServiceProvider sp = services.BuildServiceProvider();
        Assert.IsType<SystemdRunLaunchWrapper>(sp.GetRequiredService<IPoolLaunchWrapper>());
        Assert.Same(sp.GetRequiredService<LinuxPoolHostOptions>(), sp.GetRequiredService<IPoolHostPaths>());
    }

    [Fact]
    public void Off_linux_no_wrapper_or_host_paths_are_registered()
    {
        var services = new ServiceCollection();
        BrowserPoolLinuxHostComponent.AddServices(services, new ConfigurationBuilder().Build(), isLinux: false);

        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IPoolLaunchWrapper));
        Assert.DoesNotContain(services, d => d.ServiceType == typeof(IPoolHostPaths));
    }

    [Fact]
    public void Off_linux_the_default_systemd_setting_is_ignored_and_the_launch_runs_unwrapped()
    {
        var lines = new List<string>();
        var services = new ServiceCollection();
        services.AddOptions<BrowserPoolOptions>();
        services.AddSingleton<ILogger<BrowserPoolOptions>>(new CapturingLogger(lines));
        BrowserPoolLinuxHostComponent.AddServices(services, new ConfigurationBuilder().Build(), isLinux: false);

        using ServiceProvider sp = services.BuildServiceProvider();
        BrowserPoolOptions options = sp.GetRequiredService<IOptions<BrowserPoolOptions>>().Value;
        Assert.False(options.UseSystemdRun);

        // No wrapper is registered off Linux: the launch is built without the scope prefix and is not refused.
        PoolLaunchSpec spec = PoolCommandLine.Build(options, "sess1", 3, new PoolSessionRequest("agent-1"), _egress);
        Assert.DoesNotContain("systemd-run", spec.Launch);
        Assert.Contains("/usr/bin/setpriv", spec.Launch);
        Assert.Single(lines, l => l.Contains("UseSystemdRun is ignored on this host", StringComparison.Ordinal));
    }

    [Fact]
    public void Off_linux_the_ignore_line_is_not_written_when_the_setting_is_already_off()
    {
        var lines = new List<string>();
        var services = new ServiceCollection();
        services.AddOptions<BrowserPoolOptions>().Configure(o => o.UseSystemdRun = false);
        services.AddSingleton<ILogger<BrowserPoolOptions>>(new CapturingLogger(lines));
        BrowserPoolLinuxHostComponent.AddServices(services, new ConfigurationBuilder().Build(), isLinux: false);

        using ServiceProvider sp = services.BuildServiceProvider();
        Assert.False(sp.GetRequiredService<IOptions<BrowserPoolOptions>>().Value.UseSystemdRun);
        Assert.Empty(lines);
    }

    private sealed class CapturingLogger(List<string> lines) : ILogger<BrowserPoolOptions>
    {
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter) =>
            lines.Add(formatter(state, exception));
    }
}
