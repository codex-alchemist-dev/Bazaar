using System.Reflection;
using Bazaar.Server.VmEnvironment.Abstractions;
using Bazaar.Testing.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Bazaar.Server.VmEnvironment.Postgres.Tests;

/// <summary>A cloned database with this module's <c>vm_environment</c> migration applied.</summary>
public class WaitlistDb : PgFixture, IAsyncLifetime
{
    public PostgresEnvironmentWaitlistStore Store => new(DataSource);

    public override async ValueTask InitializeAsync()
    {
        if (PgSource.IsUnsupportedHost)
            return;
        await base.InitializeAsync();
        var assembly = typeof(PostgresEnvironmentWaitlistStore).Assembly;
        var names = assembly.GetManifestResourceNames()
            .Where(n => n.EndsWith(".sql", StringComparison.Ordinal) && n.Contains(".components.vm_environment.", StringComparison.Ordinal))
            .OrderBy(n => n, StringComparer.Ordinal)
            .ToList();
        Assert.NotEmpty(names);
        foreach (var name in names)
        {
            await using var stream = assembly.GetManifestResourceStream(name)!;
            using var reader = new StreamReader(stream);
            await using var conn = await DataSource.OpenConnectionAsync(TestContext.Current.CancellationToken);
            await using var cmd = new NpgsqlCommand(await reader.ReadToEndAsync(), conn);
            await cmd.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
        }
    }
}

public sealed class PostgresEnvironmentWaitlistStoreTests : WaitlistDb
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task An_enqueued_agent_is_pending_and_survives_a_new_store_instance()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var agent = Guid.NewGuid();
        await Store.EnqueueAsync(agent, Ct);

        // A second instance over the same database is what a restarted host sees.
        Assert.Contains(agent, await new PostgresEnvironmentWaitlistStore(DataSource).ListPendingAsync(Ct));
    }

    [Fact]
    public async Task Passes_count_up_then_the_last_one_removes_the_agent()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var agent = Guid.NewGuid();
        await Store.EnqueueAsync(agent, Ct);

        Assert.True(await Store.CountPassAsync(agent, 3, Ct));
        Assert.True(await Store.CountPassAsync(agent, 3, Ct));
        Assert.False(await Store.CountPassAsync(agent, 3, Ct));
        Assert.DoesNotContain(agent, await Store.ListPendingAsync(Ct));
    }

    [Fact]
    public async Task Counting_a_pass_for_an_agent_that_is_not_waiting_is_false()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        Assert.False(await Store.CountPassAsync(Guid.NewGuid(), 5, Ct));
    }

    [Fact]
    public async Task Enqueue_again_resets_the_pass_count_and_remove_is_idempotent()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var agent = Guid.NewGuid();
        await Store.EnqueueAsync(agent, Ct);
        Assert.True(await Store.CountPassAsync(agent, 2, Ct));
        await Store.EnqueueAsync(agent, Ct);
        Assert.True(await Store.CountPassAsync(agent, 2, Ct));

        await Store.RemoveAsync(agent, Ct);
        await Store.RemoveAsync(agent, Ct);
        Assert.DoesNotContain(agent, await Store.ListPendingAsync(Ct));
    }
}

/// <summary>Pure tests: no database.</summary>
public class RegistrationTests
{
    private sealed class FakeStore : IEnvironmentWaitlistStore
    {
        public Task EnqueueAsync(Guid agentId, CancellationToken ct) => Task.CompletedTask;

        public Task<IReadOnlyList<Guid>> ListPendingAsync(CancellationToken ct) => Task.FromResult<IReadOnlyList<Guid>>([]);

        public Task<bool> CountPassAsync(Guid agentId, int maxPasses, CancellationToken ct) => Task.FromResult(false);

        public Task RemoveAsync(Guid agentId, CancellationToken ct) => Task.CompletedTask;
    }

    private static IEnvironmentWaitlistStore Resolve(IServiceCollection services)
    {
        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Port=1;Database=unused;Username=unused");
        services.AddSingleton(dataSource);
        using var provider = services.BuildServiceProvider();
        return provider.GetRequiredService<IEnvironmentWaitlistStore>();
    }

    [Fact]
    public void Registration_wins_after_a_pre_registered_default()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IEnvironmentWaitlistStore, FakeStore>();
        services.AddBazaarVmEnvironmentPostgres();
        Assert.IsType<PostgresEnvironmentWaitlistStore>(Resolve(services));
    }

    [Fact]
    public void Registration_wins_when_the_default_is_added_with_TryAdd_after_it()
    {
        var services = new ServiceCollection();
        services.AddBazaarVmEnvironmentPostgres();
        services.TryAddSingleton<IEnvironmentWaitlistStore, FakeStore>();
        Assert.IsType<PostgresEnvironmentWaitlistStore>(Resolve(services));
    }

    [Fact]
    public void The_migration_is_embedded()
    {
        var names = typeof(PostgresEnvironmentWaitlistStore).Assembly.GetManifestResourceNames();
        Assert.Contains(names, n => n.EndsWith("0001_waitlist.sql", StringComparison.Ordinal));
    }
}
