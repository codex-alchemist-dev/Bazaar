using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Bazaar.Server.Identity.Kek;

/// <summary>
/// One generation in a persisted keyset. <see cref="Key"/> is null for generation 1 (its key is the anchor key file, never copied or rewritten) and
/// for a keyset read as metadata only; it is 32 bytes for every other generation a store holds.
/// </summary>
public sealed record KekKeysetEntry(int Generation, KekGenerationState State, DateTimeOffset CreatedAt, DateTimeOffset? RetiredAt, byte[]? Key);

/// <summary>The persisted keyset: the active generation, the next number to hand out (numbers are never reused) and the entries.</summary>
public sealed record KekKeysetState(int Active, int Next, IReadOnlyList<KekKeysetEntry> Entries)
{
    /// <summary>Zeroes every key the state holds (a state that failed to become a provider).</summary>
    public void ClearKeys()
    {
        foreach (var entry in Entries)
        {
            if (entry.Key is not null)
            {
                CryptographicOperations.ZeroMemory(entry.Key);
            }
        }
    }
}

/// <summary>
/// Durable storage of a keyset beside the KEK's key (doc 14, "Versioned KEK ids"). A save is atomic: after a crash a load sees the state before the save
/// or the state after it, so the active pointer never points at nothing.
/// </summary>
public interface IKekKeysetStore
{
    /// <summary>The persisted keyset, or null when none was ever saved (generation 1 only).</summary>
    ValueTask<KekKeysetState?> LoadAsync(CancellationToken cancellationToken);

    /// <summary>Persists <paramref name="state"/> atomically. Key bytes of generations that left the state are destroyed.</summary>
    ValueTask SaveAsync(KekKeysetState state, CancellationToken cancellationToken);
}

/// <summary>Binary form of a keyset (magic <c>BZKS</c>, version 1). Strict: any malformed input is an <see cref="InvalidDataException"/>, never a partial keyset.</summary>
internal static class KekKeysetCodec
{
    public const int MaxEntries = 4096;

    private const byte _version = 1;
    private static readonly byte[] _magic = "BZKS"u8.ToArray();

    public static bool StartsWithMagic(ReadOnlySpan<byte> bytes) => bytes.Length >= _magic.Length && bytes[.._magic.Length].SequenceEqual(_magic);

    /// <summary>Encodes the keyset; with <paramref name="includeKeys"/> false the key bytes are left out (the metadata file of a per-generation store).</summary>
    public static byte[] Encode(KekKeysetState state, bool includeKeys)
    {
        using var stream = new MemoryStream();
        stream.Write(_magic);
        stream.WriteByte(_version);
        stream.WriteByte(includeKeys ? (byte)1 : (byte)0);
        WriteInt(stream, state.Active);
        WriteInt(stream, state.Next);
        WriteInt(stream, state.Entries.Count);
        foreach (var entry in state.Entries)
        {
            WriteInt(stream, entry.Generation);
            stream.WriteByte((byte)entry.State);
            WriteLong(stream, entry.CreatedAt.UtcTicks);
            WriteLong(stream, entry.RetiredAt?.UtcTicks ?? 0);
            if (includeKeys && entry.Generation != 1)
            {
                if (entry.Key is not { Length: KekKeyFile.KeySize })
                {
                    throw new InvalidOperationException("A keyset generation has no 32-byte key to store.");
                }

                stream.Write(entry.Key);
            }
        }

        return stream.ToArray();
    }

    /// <summary>Decodes a keyset. <paramref name="hasKeys"/> tells whether the bytes carried key material.</summary>
    public static KekKeysetState Decode(ReadOnlySpan<byte> bytes, out bool hasKeys)
    {
        var reader = new Reader(bytes);
        if (!StartsWithMagic(bytes))
        {
            throw new InvalidDataException("The KEK keyset is malformed.");
        }

        reader.Skip(_magic.Length);
        if (reader.Byte() != _version)
        {
            throw new InvalidDataException("The KEK keyset has an unknown version.");
        }

        hasKeys = reader.Byte() == 1;
        var active = reader.Int();
        var next = reader.Int();
        var count = reader.Int();
        if (count is < 1 or > MaxEntries)
        {
            throw new InvalidDataException("The KEK keyset is malformed.");
        }

        var entries = new List<KekKeysetEntry>(count);
        var seen = new HashSet<int>();
        for (var i = 0; i < count; i++)
        {
            var generation = reader.Int();
            var state = (KekGenerationState)reader.Byte();
            var created = Time(reader.Long());
            var retiredTicks = reader.Long();
            byte[]? key = null;
            if (hasKeys && generation != 1)
            {
                key = reader.Bytes(KekKeyFile.KeySize);
            }

            if (generation < 1 || generation >= next || !Enum.IsDefined(state) || !seen.Add(generation))
            {
                throw new InvalidDataException("The KEK keyset is malformed.");
            }

            entries.Add(new KekKeysetEntry(generation, state, created, retiredTicks == 0 ? null : Time(retiredTicks), key));
        }

        if (!reader.AtEnd || entries.Count(e => e.State == KekGenerationState.Active) != 1 || entries.Count(e => e.State == KekGenerationState.Candidate) > 1
            || entries.Single(e => e.State == KekGenerationState.Active).Generation != active)
        {
            throw new InvalidDataException("The KEK keyset is malformed.");
        }

        return new KekKeysetState(active, next, entries.OrderBy(e => e.Generation).ToList());
    }

    private static DateTimeOffset Time(long ticks) =>
        ticks < 1 || ticks > DateTime.MaxValue.Ticks ? throw new InvalidDataException("The KEK keyset is malformed.") : new DateTimeOffset(ticks, TimeSpan.Zero);

    private static void WriteInt(Stream stream, int value)
    {
        Span<byte> buffer = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(buffer, value);
        stream.Write(buffer);
    }

    private static void WriteLong(Stream stream, long value)
    {
        Span<byte> buffer = stackalloc byte[8];
        BinaryPrimitives.WriteInt64BigEndian(buffer, value);
        stream.Write(buffer);
    }

    private ref struct Reader(ReadOnlySpan<byte> bytes)
    {
        private readonly ReadOnlySpan<byte> _bytes = bytes;
        private int _at;

        public readonly bool AtEnd => _at == _bytes.Length;

        public void Skip(int count) => Take(count);

        public byte Byte() => Take(1)[0];

        public int Int() => BinaryPrimitives.ReadInt32BigEndian(Take(4));

        public long Long() => BinaryPrimitives.ReadInt64BigEndian(Take(8));

        public byte[] Bytes(int count) => Take(count).ToArray();

        private ReadOnlySpan<byte> Take(int count)
        {
            if (_bytes.Length - _at < count)
            {
                throw new InvalidDataException("The KEK keyset is malformed.");
            }

            var slice = _bytes.Slice(_at, count);
            _at += count;
            return slice;
        }
    }
}
