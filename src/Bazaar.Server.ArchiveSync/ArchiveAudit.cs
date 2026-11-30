using System.Text;
using System.Text.Json;
using Bazaar.Server.Security.Audit;
using Cdax.Core;

namespace Bazaar.Server.ArchiveSync;

/// <summary>Writes archive-sync audit entries. The actor is always a <see cref="Principal"/>; scheduled runs are <c>service:archive-sync</c>.</summary>
internal sealed class ArchiveAudit(IAuditLog log, TimeProvider time)
{
    /// <summary>The principal of scheduled and automatic actions.</summary>
    public static Principal Service { get; } = Principal.Service("archive-sync");

    public Task AppendAsync(Principal actor, string kind, CancellationToken ct, params (string Key, object Value)[] payload)
    {
        using var stream = new MemoryStream();
        using (var writer = new Utf8JsonWriter(stream))
        {
            writer.WriteStartObject();
            foreach (var (key, value) in payload.OrderBy(p => p.Key, StringComparer.Ordinal))
            {
                switch (value)
                {
                    case int i:
                        writer.WriteNumber(key, i);
                        break;
                    case bool b:
                        writer.WriteBoolean(key, b);
                        break;
                    default:
                        writer.WriteString(key, value.ToString());
                        break;
                }
            }

            writer.WriteEndObject();
        }

        return log.AppendAsync(new AuditEntry(time.GetUtcNow(), actor.ToString(), kind, Encoding.UTF8.GetString(stream.ToArray())), ct);
    }
}
