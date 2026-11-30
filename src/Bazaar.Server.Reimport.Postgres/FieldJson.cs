using System.Buffers;
using System.Text;
using System.Text.Json;
using Npgsql;

namespace Bazaar.Server.Reimport.Postgres;

/// <summary>Reads and writes the projected field maps (<c>fields jsonb</c>) and the small parameter helpers the stores share.</summary>
internal static class FieldJson
{
    /// <summary>Writes a field map as a JSON object. A null value is a JSON null, which stays different from the empty string.</summary>
    public static string Write(IReadOnlyDictionary<string, string?> fields)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            foreach (var (name, value) in fields.OrderBy(f => f.Key, StringComparer.Ordinal))
            {
                if (value is null)
                {
                    writer.WriteNull(name);
                }
                else
                {
                    writer.WriteString(name, value);
                }
            }

            writer.WriteEndObject();
        }

        return Encoding.UTF8.GetString(buffer.WrittenSpan);
    }

    /// <summary>Reads a field map written by <see cref="Write"/>.</summary>
    public static Dictionary<string, string?> Read(string json)
    {
        using var doc = JsonDocument.Parse(json);
        var fields = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var property in doc.RootElement.EnumerateObject())
        {
            fields[property.Name] = property.Value.ValueKind == JsonValueKind.Null ? null : property.Value.GetString();
        }

        return fields;
    }

    /// <summary>A typed parameter. Positional, so the SQL uses <c>$1</c>, <c>$2</c> and so on.</summary>
    public static NpgsqlParameter P<T>(T value) => new NpgsqlParameter<T> { TypedValue = value };

    /// <summary><c>timestamptz</c> takes UTC only, so every instant is converted before it is written.</summary>
    public static NpgsqlParameter P(DateTimeOffset value) => new NpgsqlParameter<DateTimeOffset> { TypedValue = value.ToUniversalTime() };

    /// <inheritdoc cref="P(DateTimeOffset)" />
    public static NpgsqlParameter P(DateTimeOffset? value) =>
        new NpgsqlParameter<DateTimeOffset?> { TypedValue = value?.ToUniversalTime() };
}
