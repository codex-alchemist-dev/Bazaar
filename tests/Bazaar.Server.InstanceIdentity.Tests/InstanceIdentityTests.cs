using Bazaar.Server.InstanceIdentity;
using Cdax.Setup;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.InstanceIdentity.Tests;

internal sealed class FakeProvisioner(params Func<string>[] attempts) : IInstanceIdProvisioner
{
    public int Calls { get; private set; }

    public Task<string> EnsureAsync(CancellationToken cancellationToken = default)
    {
        var attempt = attempts[Math.Min(Calls, attempts.Length - 1)];
        Calls++;
        return Task.FromResult(attempt());
    }
}

public sealed class InstanceIdentityTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static SetupApplyContext Context() => new("hash", SetupEntryPath.Cli, "operator", null, null, SetupStateSnapshot.Empty, []);

    [Fact]
    public async Task The_step_succeeds_and_names_no_id()
    {
        var provisioner = new FakeProvisioner(() => "0197f0a0-0000-7000-8000-000000000001");
        var result = await new InstanceIdentityStep(provisioner).ApplyAsync(Plan(), Context(), Ct);

        Assert.True(result.Succeeded);
        Assert.Null(result.Message);
        Assert.Equal(1, provisioner.Calls);
    }

    [Fact]
    public async Task The_step_fails_closed_when_the_store_throws()
    {
        var provisioner = new FakeProvisioner(() => throw new InvalidOperationException("secret connection detail"));
        var result = await new InstanceIdentityStep(provisioner).ApplyAsync(Plan(), Context(), Ct);

        Assert.False(result.Succeeded);
        Assert.DoesNotContain("secret", result.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_step_fails_when_the_store_returns_no_id()
    {
        var result = await new InstanceIdentityStep(new FakeProvisioner(() => " ")).ApplyAsync(Plan(), Context(), Ct);
        Assert.False(result.Succeeded);
    }

    [Fact]
    public void The_step_has_a_stable_id_and_runs_before_the_first_run_seed()
    {
        var step = new InstanceIdentityStep(new FakeProvisioner(() => "x"));
        Assert.Equal("instance.identity", step.Id);
        Assert.True(step.Order < 135);
    }

    [Fact]
    public async Task Startup_ensures_the_id_once_and_stops()
    {
        var provisioner = new FakeProvisioner(() => "id-1");
        using var service = new InstanceIdentityStartup(provisioner, new FakeTimeProvider());

        await service.StartAsync(Ct);
        await service.ExecuteTask!;

        Assert.True(service.Ensured);
        Assert.Equal(1, provisioner.Calls);
    }

    [Fact]
    public async Task Startup_retries_while_the_database_is_unavailable_and_never_throws()
    {
        var time = new FakeTimeProvider();
        var provisioner = new FakeProvisioner(() => throw new InvalidOperationException("down"), () => throw new InvalidOperationException("down"), () => "id-1");
        using var service = new InstanceIdentityStartup(provisioner, time);

        await service.StartAsync(Ct);
        for (var i = 0; i < 100 && !service.Ensured; i++)
        {
            time.Advance(TimeSpan.FromMinutes(6));
            await Task.Delay(10, Ct);
        }

        Assert.True(service.Ensured);
        Assert.Equal(3, provisioner.Calls);
    }

    [Fact]
    public async Task Startup_without_a_provisioner_does_nothing()
    {
        using var service = new InstanceIdentityStartup(null, new FakeTimeProvider());
        await service.StartAsync(Ct);
        await service.ExecuteTask!;
        Assert.False(service.Ensured);
    }

    [Fact]
    public async Task Startup_stops_cleanly_when_cancelled_while_waiting()
    {
        var provisioner = new FakeProvisioner(() => throw new InvalidOperationException("down"));
        using var service = new InstanceIdentityStartup(provisioner, new FakeTimeProvider());
        await service.StartAsync(Ct);
        await service.StopAsync(Ct);
        Assert.False(service.Ensured);
    }

    [Fact]
    public void The_component_has_a_described_manifest_and_registers_the_hosted_service()
    {
        var manifest = InstanceIdentityComponent.ManifestDefinition;
        Assert.False(string.IsNullOrWhiteSpace(manifest.Description));
        Assert.NotEmpty(manifest.Tags!);

        var services = new ServiceCollection();
        new InstanceIdentityComponent().AddServices(services, new ConfigurationBuilder().Build());
        Assert.Contains(services, d => d.ServiceType == typeof(IHostedService));
    }

    [Fact]
    public void The_setup_extension_registers_the_step()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IInstanceIdProvisioner>(new FakeProvisioner(() => "x"));
        services.AddInstanceIdentitySetup();
        using var sp = services.BuildServiceProvider();
        Assert.IsType<InstanceIdentityStep>(Assert.Single(sp.GetServices<ISetupStep>()));
    }

    private static SetupPlan Plan() => new();
}
