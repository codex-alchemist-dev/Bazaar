using Bazaar.Testing.Postgres;
using Cdax.Notifications;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Notifications.Postgres.Tests;

public sealed class PostgresReceiptStoreTests
{
    private static readonly ChannelId _channel = new("push.test");

    [Fact]
    public void The_registration_adds_the_postgres_store()
    {
        var services = new ServiceCollection().AddNotificationsPostgres();

        Assert.Equal(typeof(PostgresReceiptStore), Assert.Single(services, d => d.ServiceType == typeof(IReceiptStore)).ImplementationType);
    }

    [Fact]
    public async Task A_completed_key_returns_its_receipt_after_a_new_store_instance_opens_the_same_database()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ReceiptDatabase.CreateAsync(ct);
        var first = new PostgresReceiptStore(db.DataSource);
        Assert.Equal(ReservationKind.Reserved, (await first.ReserveAsync(_channel, "k1", ct)).Kind);
        await first.CompleteAsync(_channel, new DeliveryReceipt("k1", "msg-1", false), ct);

        var again = await new PostgresReceiptStore(db.DataSource).ReserveAsync(_channel, "k1", ct);

        Assert.Equal(ReservationKind.Existing, again.Kind);
        Assert.Equal("msg-1", again.Receipt!.ChannelMessageId);
    }

    [Fact]
    public async Task A_second_reserve_is_in_flight_until_the_first_releases_it()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ReceiptDatabase.CreateAsync(ct);
        var store = new PostgresReceiptStore(db.DataSource);
        Assert.Equal(ReservationKind.Reserved, (await store.ReserveAsync(_channel, "k2", ct)).Kind);

        Assert.Equal(ReservationKind.InFlight, (await store.ReserveAsync(_channel, "k2", ct)).Kind);
        await store.ReleaseAsync(_channel, "k2", ct);

        Assert.Equal(ReservationKind.Reserved, (await store.ReserveAsync(_channel, "k2", ct)).Kind);
    }

    [Fact]
    public async Task A_stale_in_flight_row_is_taken_over()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "Windows without BAZAAR_TEST_PG: no test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await ReceiptDatabase.CreateAsync(ct);
        var store = new PostgresReceiptStore(db.DataSource);
        await store.ReserveAsync(_channel, "k3", ct);
        await using (var age = db.DataSource.CreateCommand("UPDATE notification_receipt SET reserved_at = now() - interval '1 hour'"))
        {
            await age.ExecuteNonQueryAsync(ct);
        }

        Assert.Equal(ReservationKind.Reserved, (await store.ReserveAsync(_channel, "k3", ct)).Kind);
    }
}
