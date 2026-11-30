using Bazaar.Server.Modules.Health;
using Cdax.Core;
using Cdax.Kodo.Modules;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Modules.Tests.Health;

public sealed class ProbedModuleHealthTests
{
    private static readonly ComponentManifest _manifest = new("probed", "0.1.0", ComponentKind.Feature, ["dep"], ["soft"]);

    private sealed class Present;

    private static IModuleHealth Build(Action<IServiceCollection> register, params ModuleProbe[] probes)
    {
        var services = new ServiceCollection();
        register(services);
        services.AddModuleHealth(_manifest, probes);
        return services.BuildServiceProvider().GetRequiredService<IModuleHealth>();
    }

    [Fact]
    public async Task All_probes_ok_passes_and_says_probes_not_manifest()
    {
        var health = Build(s => s.AddSingleton<Present>(), ModuleProbe.Resolves<Present>("present"));

        var ready = await health.ReadinessAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Pass, ready.Status);
        Assert.Equal("probes", ready.Facts!["coverage"]);
        Assert.Equal("probed", health.ModuleId);
        Assert.Equal("dep", Assert.Single(health.Dependencies).Id);
        Assert.Equal(HealthStatus.Pass, (await health.LivenessAsync(TestContext.Current.CancellationToken)).Status);
    }

    [Fact]
    public async Task A_not_wired_probe_warns_and_names_the_probe()
    {
        var health = Build(_ => { }, ModuleProbe.Resolves<Present>("present"));

        var ready = await health.ReadinessAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Warn, ready.Status);
        Assert.Contains("present", ready.Reason);
    }

    [Fact]
    public async Task A_throwing_probe_fails_and_hides_the_exception_text()
    {
        var health = Build(
            s => s.AddSingleton<Present>(),
            ModuleProbe.Resolves<Present>("fine-probe"),
            ModuleProbe.Of("bad", _ => throw new InvalidOperationException("secret detail")));

        var ready = await health.ReadinessAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Fail, ready.Status);
        Assert.Contains("bad", ready.Reason);
        Assert.DoesNotContain("secret", ready.Reason);
        Assert.DoesNotContain("fine-probe", ready.Reason);
    }

    [Fact]
    public async Task Cancellation_is_not_swallowed()
    {
        var health = Build(_ => { }, new ModuleProbe("slow", async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return ProbeOutcome.Ok;
        }));
        using var cts = new CancellationTokenSource(20);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () => await health.ReadinessAsync(cts.Token));
    }

    [Fact]
    public async Task Self_test_runs_the_probes_and_is_never_a_pass_when_a_probe_is_not_wired()
    {
        var ct = TestContext.Current.CancellationToken;
        var ok = Build(s => s.AddSingleton<Present>(), ModuleProbe.Resolves<Present>());
        var warn = Build(_ => { }, ModuleProbe.Resolves<Present>());

        Assert.Equal(HealthStatus.Pass, (await ok.SelfTestAsync(SelfTestScope.Quick, ct)).Status);
        Assert.Equal(HealthStatus.Unknown, (await warn.SelfTestAsync(SelfTestScope.Quick, ct)).Status);
    }

    [Fact]
    public void No_probes_falls_back_to_the_manifest_contract()
    {
        var services = new ServiceCollection();
        services.AddModuleHealth(_manifest);
        var health = services.BuildServiceProvider().GetRequiredService<IModuleHealth>();

        Assert.IsType<ManifestModuleHealth>(health);
    }
}
