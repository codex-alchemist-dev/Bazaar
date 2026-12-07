using Bazaar.Server.CompanyBuild.Postgres;
using Cdax.Kodo.Modules;
using Xunit;

namespace Bazaar.ModuleRebuild.Tests;

/// <summary>The module's readiness reports a rebuild whose lease expired (a host stopped mid-rebuild) instead of passing.</summary>
public sealed class ModuleRebuildHealthTests
{
    private sealed class Jobs(int expired, bool throws = false) : IRebuildJobs
    {
        public Task<RebuildJob?> ClaimNextAsync(CancellationToken ct = default) => Task.FromResult<RebuildJob?>(null);

        public Task<bool> CompleteAsync(string buildId, bool succeeded, string? reportSummary, CancellationToken ct = default) => Task.FromResult(false);

        public Task<bool> ReleaseAsync(string buildId, string? reportSummary, CancellationToken ct = default) => Task.FromResult(false);

        public Task<int> CountExpiredLeasesAsync(CancellationToken ct = default) => throws ? throw new InvalidOperationException("down") : Task.FromResult(expired);
    }

    private static ModuleRebuildHealth Health(IRebuildJobs? jobs) => new(ModuleRebuildComponent.ManifestDefinition, jobs);

    [Fact]
    public async Task Passes_with_no_expired_lease_and_with_no_queue()
    {
        Assert.Equal(HealthStatus.Pass, (await Health(new Jobs(0)).ReadinessAsync(TestContext.Current.CancellationToken)).Status);
        Assert.Equal(HealthStatus.Pass, (await Health(null).ReadinessAsync(TestContext.Current.CancellationToken)).Status);
    }

    [Fact]
    public async Task Warns_and_counts_a_job_whose_lease_expired()
    {
        var result = await Health(new Jobs(2)).ReadinessAsync(TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Warn, result.Status);
        Assert.Equal("2", result.Facts!["expired_leases"]);
    }

    [Fact]
    public async Task Is_unknown_never_pass_when_the_queue_cannot_be_read()
    {
        Assert.Equal(HealthStatus.Unknown, (await Health(new Jobs(0, throws: true)).ReadinessAsync(TestContext.Current.CancellationToken)).Status);
    }
}
