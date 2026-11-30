namespace Bazaar.Server.Identity.Kek;

/// <summary>One live wrapped data key, with the associated data it was wrapped under.</summary>
public sealed record KekWrapRecord(Guid Id, byte[] Wrapped, byte[] AssociatedData);

/// <summary>
/// The rows a KEK re-wrap walks (doc 14 rotation: re-wrap DEKs, never re-encrypt rows). Implementations are keyset-paged by id
/// and replace a wrap only when the stored bytes still equal the expected bytes (compare-and-set).
/// </summary>
public interface IKekRewrapStore
{
    /// <summary>Live rows (not destroyed) with id greater than <paramref name="afterId"/>, ordered by id, at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<KekWrapRecord>> ListLiveWrapsAsync(Guid? afterId, int limit, CancellationToken ct);

    /// <summary>
    /// Stores <paramref name="replacement"/> only if the row still holds <paramref name="expected"/>, and records <paramref name="kekId"/>
    /// as the KEK that now wraps it where the table keeps one (<c>soul_dek.kek_id</c>). Returns false when the row changed.
    /// </summary>
    Task<bool> ReplaceWrapAsync(Guid id, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct);
}

/// <summary>Receives re-wrap audit events (doc 15 <c>audit_log</c>). The host adapts its audit log to this seam.</summary>
/// <summary>
/// One live wrap in a store keyed by text (the secret store's <c>secret_scope_key</c>). Its associated data depends on the KEK id, so
/// <see cref="AssociatedDataFor"/> gives the associated data for a given KEK id (it is not one fixed value as in <see cref="KekWrapRecord"/>).
/// </summary>
/// <param name="Key">The row key, for example the secret scope key.</param>
/// <param name="KekId">The id of the KEK the wrap was made under.</param>
/// <param name="Wrapped">The wrapped key.</param>
/// <param name="AssociatedDataFor">The associated data a wrap under the given KEK id uses.</param>
public sealed record KekKeyedWrapRecord(string Key, string KekId, byte[] Wrapped, Func<string, byte[]> AssociatedDataFor);

/// <summary>A store of wraps keyed by text, re-wrapped like <see cref="IKekRewrapStore"/> (doc 14, one re-wrap for every key the host KEK wraps).</summary>
public interface IKekKeyedRewrapStore
{
    /// <summary>Live wraps with a key after <paramref name="afterKey"/> (null means from the start), in key order, at most <paramref name="limit"/>.</summary>
    Task<IReadOnlyList<KekKeyedWrapRecord>> ListLiveWrapsAsync(string? afterKey, int limit, CancellationToken ct);

    /// <summary>Replaces the wrap and KEK id when the row still holds <paramref name="expected"/>. False when it changed meanwhile.</summary>
    Task<bool> ReplaceWrapAsync(string key, ReadOnlyMemory<byte> expected, ReadOnlyMemory<byte> replacement, string kekId, CancellationToken ct);
}

public interface IKekAuditSink
{
    Task RecordAsync(string kind, string payloadJson, CancellationToken ct);
}
