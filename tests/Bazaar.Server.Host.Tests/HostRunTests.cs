using Bazaar.Server.Host.Startup;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.Host.Tests;

/// <summary>Chaos finding A4: a refused start or a stop that cancels hosted services ends the process with the designed exit code, never an unhandled exception.</summary>
public sealed class HostRunTests
{
    private sealed class ThrowingService(Func<IHostApplicationLifetime, HostExitCode, Exception> failure, IHostApplicationLifetime lifetime, HostExitCode exit) : IHostedService
    {
        public Task StartAsync(CancellationToken cancellationToken)
        {
            var ex = failure(lifetime, exit);
            return Task.FromException(ex);
        }

        public Task StopAsync(CancellationToken cancellationToken) => Task.CompletedTask;
    }

    private sealed class ListenerProbe : IHostedService
    {
        public bool Stopped { get; private set; }

        public Task StartAsync(CancellationToken cancellationToken) => Task.CompletedTask;

        public Task StopAsync(CancellationToken cancellationToken)
        {
            Stopped = true;
            return Task.CompletedTask;
        }
    }

    private static IHost Build(Func<IHostApplicationLifetime, HostExitCode, Exception> failure, ListenerProbe? probe = null) =>
        Microsoft.Extensions.Hosting.Host.CreateDefaultBuilder().ConfigureServices(services =>
        {
            services.AddSingleton<HostExitCode>();
            if (probe is not null)
            {
                services.AddSingleton<IHostedService>(probe); // starts before the failing service, as a listener would
            }

            services.AddHostedService(sp => new ThrowingService(failure, sp.GetRequiredService<IHostApplicationLifetime>(), sp.GetRequiredService<HostExitCode>()));
        }).Build();

    [Fact]
    public async Task A_startup_refusal_returns_exit_code_1()
    {
        using var host = Build((_, _) => new StartupRefusedException("refused"));

        Assert.Equal(1, await HostRun.RunAsync(host));
    }

    [Fact]
    public async Task A_cancelled_start_after_a_requested_stop_returns_the_designed_exit_code()
    {
        using var host = Build((lifetime, exit) =>
        {
            exit.Value = 78;
            lifetime.StopApplication();
            return new OperationCanceledException();
        });

        Assert.Equal(78, await HostRun.RunAsync(host));
    }

    [Fact]
    public async Task Several_cancellations_after_a_requested_stop_are_not_a_crash()
    {
        using var host = Build((lifetime, exit) =>
        {
            exit.Value = 1;
            lifetime.StopApplication();
            return new AggregateException(new OperationCanceledException(), new TaskCanceledException());
        });

        Assert.Equal(1, await HostRun.RunAsync(host));
    }

    [Fact]
    public async Task An_unexpected_failure_still_propagates()
    {
        using var host = Build((_, _) => new InvalidOperationException("boom"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => HostRun.RunAsync(host));
    }

    [Fact]
    public async Task A_refused_start_stops_the_services_that_already_started()
    {
        var probe = new ListenerProbe();
        using var host = Build((_, _) => new StartupRefusedException("refused"), probe);

        await HostRun.RunAsync(host);

        Assert.True(probe.Stopped);
    }
}
