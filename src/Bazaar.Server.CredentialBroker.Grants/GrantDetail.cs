using System.Buffers;
using System.Text.Json;
using Bazaar.Server.Identity;

namespace Bazaar.Server.CredentialBroker.Grants;

/// <summary>
/// Optional kind-specific detail an owner-approved grant carries next to the base row (for example the WAG authorization server and resources,
/// doc 48 section 10 "Grant shape"). The Grants module treats it as opaque: a <paramref name="Kind"/> name and a JSON object. The detail is part of the
/// approval's arguments hash, so an approval for one detail cannot write another.
/// </summary>
/// <param name="Kind">The detail kind (for example <c>wag</c>); selects the <see cref="IGrantDetailWriter"/>.</param>
/// <param name="Body">The detail as a JSON object.</param>
public sealed record GrantDetail(string Kind, JsonElement Body)
{
    /// <summary>Longest accepted detail kind name, in characters.</summary>
    public const int MaxKindLength = 32;

    /// <summary>True when the kind name is short, lower-case ASCII letters, digits and hyphens, and the body is a JSON object.</summary>
    public bool IsWellFormed() =>
        Kind is { Length: > 0 and <= MaxKindLength } && Kind.All(c => c is (>= 'a' and <= 'z') or (>= '0' and <= '9') or '-')
        && Body.ValueKind == JsonValueKind.Object;

    /// <summary>Writes the body with object members sorted by ordinal name at every level, so equal details hash equally whatever the client's member order.</summary>
    internal static void WriteCanonical(Utf8JsonWriter w, JsonElement e)
    {
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                w.WriteStartObject();
                foreach (var p in e.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    w.WritePropertyName(p.Name);
                    WriteCanonical(w, p.Value);
                }

                w.WriteEndObject();
                break;
            case JsonValueKind.Array:
                w.WriteStartArray();
                foreach (var item in e.EnumerateArray())
                {
                    WriteCanonical(w, item);
                }

                w.WriteEndArray();
                break;
            default:
                e.WriteTo(w);
                break;
        }
    }

    /// <summary>The canonical text of <see cref="Body"/>.</summary>
    internal string CanonicalBody()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var w = new Utf8JsonWriter(buffer))
        {
            WriteCanonical(w, Body);
        }

        return System.Text.Encoding.UTF8.GetString(buffer.WrittenSpan);
    }
}

/// <summary>
/// The extension seam of the grant route: a module that keeps its own detail next to the base grant (the optional WAG module is the first)
/// implements this and registers it. With none registered for a request's detail kind the route refuses the request with a typed reason, and a
/// request with no detail behaves exactly as it always did.
/// </summary>
/// <remarks>
/// Atomicity: <see cref="GrantApprovalService"/> writes the base grant, then calls <see cref="SaveAsync"/>. If the save throws, the service retires the
/// base grant it just wrote (so no base row without its detail stays active) and rethrows. The owner's approval is consumed either way; a failed write
/// needs a new request. Should the retire itself fail, the base row has no detail row and a detail-driven lease refuses (fail closed).
/// </remarks>
public interface IGrantDetailWriter
{
    /// <summary>The detail kind this writer serves (lower-case, for example <c>wag</c>).</summary>
    string DetailKind { get; }

    /// <summary>Checks the detail against the base credential kind and the module's own rules. Returns the reason text, or null when it is acceptable. Never throws for a bad value.</summary>
    string? Check(CredentialKind baseKind, JsonElement body);

    /// <summary>Writes the detail of the grant the base writer just created.</summary>
    Task SaveAsync(Guid grantId, JsonElement body, CancellationToken ct = default);
}
