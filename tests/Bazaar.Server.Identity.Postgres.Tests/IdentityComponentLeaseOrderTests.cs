using Bazaar.Degradation;
using Bazaar.Server.Identity;
using Bazaar.Server.Identity.Leases;
using Bazaar.Server.Identity.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.Identity.Postgres.Tests;

/// <summary>
/// The identity component's fail-closed Unavailable lease store is a TryAdd fallback. The host registers the durable store first
/// (<c>AddBazaarPostgresCredentialLeases</c>, before <c>AddCdaxModules</c>), so the Postgres store must win.
/// </summary>
public sealed class IdentityComponentLeaseOrderTests
{
    [Fact]
    public void Durable_lease_store_wins_when_registered_before_the_identity_component()
    {
        var services = new ServiceCollection();
        services.AddBazaarPostgresCredentialLeases();
        new IdentityComponent().AddServices(services, new ConfigurationBuilder().Build());
        services.AddSingleton(NpgsqlDataSource.Create("Host=127.0.0.1;Database=unused"));

        using var provider = services.BuildServiceProvider();

        Assert.IsType<PostgresCredentialLeaseStore>(provider.GetRequiredService<ICredentialLeaseStore>());
    }

    [Fact]
    public async Task Unavailable_lease_store_is_the_fallback_when_no_durable_store_is_registered()
    {
        var services = new ServiceCollection();
        new IdentityComponent().AddServices(services, new ConfigurationBuilder().Build());

        using var provider = services.BuildServiceProvider();

        var store = Assert.IsType<UnavailableCredentialLeaseStore>(provider.GetRequiredService<ICredentialLeaseStore>());
        Assert.Empty(await store.ListActiveAsync("a", TestContext.Current.CancellationToken));
        Assert.True(await store.IsApprovalUsedAsync(Guid.NewGuid(), TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<PartUnavailableException>(() => store.IssueAsync(
            new LeaseId(Guid.CreateVersion7()), "a", new CredentialId(Guid.CreateVersion7()), "scope", DateTimeOffset.UnixEpoch, null, TestContext.Current.CancellationToken));
    }
}
