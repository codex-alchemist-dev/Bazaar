using Bazaar.Degradation;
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
    public async Task The_registration_records_through_the_public_recorder_over_a_store_the_test_registers()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IReviewStore>(new InMemoryReviewStore());
        services.AddBazaarReviewLedger();
        using var provider = services.BuildServiceProvider();
        var recorder = provider.GetRequiredService<IReviewRecorder>();

        Assert.True((await recorder.RecordAsync(Review("r1"), TestContext.Current.CancellationToken)).Recorded);
        Assert.True((await recorder.RecordAsync(Review("r2"), TestContext.Current.CancellationToken)).Recorded);
        var third = await recorder.RecordAsync(Review("r3"), TestContext.Current.CancellationToken);

        Assert.Equal(ReviewRefusal.TooManyReviewers, third.Refusal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Without_a_data_source_the_store_is_unavailable_and_refuses_reviews(bool withPostgres)
    {
        var services = new ServiceCollection();
        if (withPostgres)
        {
            services.AddBazaarReviewLedgerPostgres();
        }

        services.AddBazaarReviewLedger();
        using var provider = services.BuildServiceProvider();

        Assert.IsType<UnavailableReviewStore>(provider.GetRequiredService<IReviewStore>());
        await Assert.ThrowsAsync<PartUnavailableException>(() =>
            provider.GetRequiredService<IReviewRecorder>().RecordAsync(Review("r1"), TestContext.Current.CancellationToken));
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
