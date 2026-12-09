using Bazaar.Lucky.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Lucky.Postgres.Tests;

/// <summary>Checks the provider's wiring without a database: the data source is built but never opened.</summary>
public sealed class LuckyPostgresRegistrationTests
{
    private static ServiceProvider Build(Action<IServiceCollection>? extra = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(NpgsqlDataSource.Create("Host=localhost;Database=unused"));
        extra?.Invoke(services);
        services.AddBazaarLuckyPostgres();
        return services.BuildServiceProvider();
    }

    [Fact]
    public void Registration_binds_the_three_lucky_store_interfaces_to_postgres_adapters()
    {
        using var provider = Build();

        Assert.IsType<PgLuckyRunStore>(provider.GetRequiredService<ILuckyRunStore>());
        Assert.IsType<PgLuckyOptInStore>(provider.GetRequiredService<ILuckyOptInStore>());
        Assert.IsType<PgLuckyCandidateSource>(provider.GetRequiredService<ILuckyCandidateSource>());
    }

    [Fact]
    public void Registration_is_singleton_per_interface()
    {
        using var provider = Build();

        Assert.Same(provider.GetRequiredService<ILuckyRunStore>(), provider.GetRequiredService<ILuckyRunStore>());
        Assert.Same(provider.GetRequiredService<ILuckyOptInStore>(), provider.GetRequiredService<ILuckyOptInStore>());
    }

    [Fact]
    public void Registration_keeps_an_existing_registration()
    {
        var replacement = new FakeRunStore();
        using var provider = Build(s => s.AddSingleton<ILuckyRunStore>(replacement));

        Assert.Same(replacement, provider.GetRequiredService<ILuckyRunStore>());
    }

    [Fact]
    public void Manifest_names_the_lucky_provider()
    {
        Assert.Equal("lucky-postgres", LuckyPostgresComponent.ManifestDefinition.Id);
        // The run sink writes into the GC log and starts agent turns, so the provider also needs those two modules.
        Assert.Equal(["lucky", "gc", "agent-turns"], LuckyPostgresComponent.ManifestDefinition.DependsOn);
    }

    private sealed class FakeRunStore : ILuckyRunStore
    {
        public Task<int> CountStartedOnAsync(Guid ownerId, DateOnly day, CancellationToken ct) => Task.FromResult(0);

        public Task SaveAsync(LuckyStoredRun stored, CancellationToken ct) => Task.CompletedTask;

        public Task<LuckyStoredRun?> LoadAsync(string runId, CancellationToken ct) => Task.FromResult<LuckyStoredRun?>(null);
    }
}
