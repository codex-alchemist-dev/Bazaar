using Bazaar.Lucky.Postgres;
using Npgsql;

namespace Bazaar.Lucky.Postgres.Tests;

/// <summary>The sink's card step without a card writer: no database is touched, so no card is made and nothing is thrown.</summary>
public sealed class PgLuckyRunSinkTests
{
    [Fact]
    public async Task Without_a_card_writer_the_sink_makes_no_card()
    {
        using var source = NpgsqlDataSource.Create("Host=localhost;Database=unused");
        var sink = new PgLuckyRunSink(source, null!, null!, null!, null!, cards: null);

        var cardId = await sink.CreateCardAsync(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "idea", CancellationToken.None);

        Assert.Null(cardId);
    }
}
