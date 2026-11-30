using Bazaar.Server.ReviewLedger;
using Bazaar.Server.ReviewLedger.Abstractions;
using Bazaar.Server.ReviewLedger.Postgres;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Bazaar.Server.ReviewLedger.Tests;

/// <summary>Composition of the review ledger through its public registrations, with no database.</summary>
public class ReviewLedgerRegistrationTests
{
    private static ReviewRecord Review(string reviewer) =>
        new("org/r#20", reviewer, "author", "csharp", 4, true);

    [Fact]
    public async Task The_default_registration_records_through_the_public_recorder()
    {
        var services = new ServiceCollection();
        services.AddBazaarReviewLedger();
        using var provider = services.BuildServiceProvider();
        var recorder = provider.GetRequiredService<IReviewRecorder>();

        Assert.True((await recorder.RecordAsync(Review("r1"), TestContext.Current.CancellationToken)).Recorded);
        Assert.True((await recorder.RecordAsync(Review("r2"), TestContext.Current.CancellationToken)).Recorded);
        var third = await recorder.RecordAsync(Review("r3"), TestContext.Current.CancellationToken);

        Assert.Equal(ReviewRefusal.TooManyReviewers, third.Refusal);
    }

    [Fact]
    public void Without_a_data_source_the_postgres_registration_fails_closed_at_resolution()
    {
        var services = new ServiceCollection();
        services.AddBazaarReviewLedgerPostgres();
        services.AddBazaarReviewLedger();
        using var provider = services.BuildServiceProvider();

        Assert.ThrowsAny<InvalidOperationException>(() => provider.GetRequiredService<IReviewStore>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void With_a_data_source_the_postgres_store_is_used_whichever_order_the_registrations_run(bool postgresFirst)
    {
        var services = new ServiceCollection();
        if (postgresFirst)
        {
            services.AddBazaarReviewLedgerPostgres();
            services.AddBazaarReviewLedger();
        }
        else
        {
            services.AddBazaarReviewLedger();
            services.AddBazaarReviewLedgerPostgres();
        }

        using var dataSource = NpgsqlDataSource.Create("Host=127.0.0.1;Database=unused");
        services.AddSingleton(dataSource);
        using var provider = services.BuildServiceProvider();

        Assert.IsType<PgReviewStore>(provider.GetRequiredService<IReviewStore>());
    }
}
