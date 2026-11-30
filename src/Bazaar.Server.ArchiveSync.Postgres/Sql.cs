using Npgsql;

namespace Bazaar.Server.ArchiveSync.Postgres;

/// <summary>Typed positional parameters for the stores (the SQL uses <c>$1</c>, <c>$2</c> and so on).</summary>
internal static class Sql
{
    /// <summary>A typed parameter.</summary>
    public static NpgsqlParameter P<T>(T value) => new NpgsqlParameter<T> { TypedValue = value };

    /// <summary><c>timestamptz</c> takes UTC only, so every instant is converted before it is written.</summary>
    public static NpgsqlParameter P(DateTimeOffset value) => new NpgsqlParameter<DateTimeOffset> { TypedValue = value.ToUniversalTime() };

    /// <inheritdoc cref="P(DateTimeOffset)" />
    public static NpgsqlParameter P(DateTimeOffset? value) => new NpgsqlParameter<DateTimeOffset?> { TypedValue = value?.ToUniversalTime() };
}
