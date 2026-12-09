using System.Buffers;
using System.Buffers.Binary;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using Bazaar.Contracts.Wire.Codec;
using global::MessagePack;

namespace Bazaar.Wire.Codec.MessagePack;

/// <summary>
/// Helpers the generated MessagePack readers and writers call. Every decode limit lives here, so a generated reader cannot forget
/// one: depth, string length and collection length are checked as each container or string is read (doc 90 section 4.5).
/// Only the low-level <see cref="MessagePackReader"/> and <see cref="MessagePackWriter"/> are used; there is no resolver, no
/// type-name lookup and no reflection. Containers are always definite-length in MessagePack, so a reader loops a counted number
/// of entries and leaves the container with <see cref="Leave"/>.
/// </summary>
internal static class MsgPackWireRuntime
{
    private static readonly UTF8Encoding _strictUtf8 = new(false, true);

    /// <summary>Opens a map and returns its entry count; counts as one level of nesting.</summary>
    public static int ReadMapStart(ref MessagePackReader r, MsgPackLimits l)
    {
        if (r.NextMessagePackType != MessagePackType.Map) throw new WireFormatException("Expected a MessagePack map.");
        var count = r.ReadMapHeader();
        Enter(l, count);
        return count;
    }

    /// <summary>Opens an array and returns its length; counts as one level of nesting.</summary>
    public static int ReadArrayStart(ref MessagePackReader r, MsgPackLimits l)
    {
        if (r.NextMessagePackType != MessagePackType.Array) throw new WireFormatException("Expected a MessagePack array.");
        var count = r.ReadArrayHeader();
        Enter(l, count);
        return count;
    }

    /// <summary>Closes the container opened by the last <c>Read*Start</c>.</summary>
    public static void Leave(MsgPackLimits l) => l.Depth--;

    /// <summary>
    /// Reads one map key as its UTF-8 bytes into <paramref name="scratch"/> and returns the byte count. Keys must be strings. A key longer than the scratch
    /// buffer cannot equal any known field name, so it is consumed and 0 is returned, which the callers treat as an
    /// unknown key.
    /// </summary>
    public static int ReadKey(ref MessagePackReader r, MsgPackLimits l, scoped Span<byte> scratch)
    {
        if (r.NextMessagePackType != MessagePackType.String) throw new WireFormatException("A map key is not text.");
        var length = ReadStringLength(ref r, l);
        if (length > scratch.Length)
        {
            _ = r.ReadRaw(length);
            return 0;
        }

        r.ReadRaw(scratch[..length]);
        return length;
    }

    /// <summary>Reads a string header and refuses a string over the byte cap; the payload follows.</summary>
    private static int ReadStringLength(ref MessagePackReader r, MsgPackLimits l)
    {
        var length = r.ReadStringHeader();
        if (length > l.MaxStringBytes) throw new WireFormatException("A string is longer than the decode limit.");
        return length;
    }

    /// <summary>Reads a string item and skips its bytes, refusing one over the byte cap.</summary>
    private static void SkipString(ref MessagePackReader r, MsgPackLimits l) => _ = r.ReadRaw(ReadStringLength(ref r, l));

    public static string ReadText(ref MessagePackReader r, MsgPackLimits l)
    {
        if (r.NextMessagePackType != MessagePackType.String) throw new WireFormatException("Expected a string.");
        var length = ReadStringLength(ref r, l);
        if (length == 0) return string.Empty;
        if (length <= 256)
        {
            Span<byte> stack = stackalloc byte[256];
            var slice = stack[..length];
            r.ReadRaw(slice);
            return _strictUtf8.GetString(slice);
        }

        var rented = ArrayPool<byte>.Shared.Rent(length);
        try
        {
            var slice = rented.AsSpan(0, length);
            r.ReadRaw(slice);
            return _strictUtf8.GetString(slice);
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    /// <summary>Reads text that may be nil, for optional envelope fields.</summary>
    public static string? ReadOptionalText(ref MessagePackReader r, MsgPackLimits l) => r.TryReadNil() ? null : ReadText(ref r, l);

    public static Guid ReadGuid(ref MessagePackReader r, MsgPackLimits l)
    {
        var text = ReadText(ref r, l);
        if (!Guid.TryParseExact(text, "D", out var guid)) throw new WireFormatException("A GUID is malformed.");
        return guid;
    }

    /// <summary>A DateTimeOffset is the ISO 8601 round-trip string, so a payload keeps its offset exactly as JSON does.</summary>
    public static void WriteDateTimeOffset(ref MessagePackWriter w, DateTimeOffset value) =>
        w.WriteString(value.ToString("O", CultureInfo.InvariantCulture));

    public static DateTimeOffset ReadDateTimeOffset(ref MessagePackReader r, MsgPackLimits l)
    {
        var text = ReadText(ref r, l);
        if (!DateTimeOffset.TryParseExact(text, "O", CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var value))
        {
            throw new WireFormatException("A date-time is malformed.");
        }

        return value;
    }

    /// <summary>A decimal is its invariant text form: MessagePack has no decimal type and the text is exact.</summary>
    public static void WriteDecimal(ref MessagePackWriter w, decimal value) => w.WriteString(value.ToString(CultureInfo.InvariantCulture));

    public static decimal ReadDecimal(ref MessagePackReader r, MsgPackLimits l)
    {
        var text = ReadText(ref r, l);
        if (!decimal.TryParse(text, NumberStyles.Number | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out var value))
        {
            throw new WireFormatException("A decimal is malformed.");
        }

        return value;
    }

    public static byte ReadByte(ref MessagePackReader r) => checked((byte)r.ReadUInt32());

    /// <summary>A float array is one <c>bin</c> of little-endian IEEE 754 binary32 values.</summary>
    public static void WriteFloat32Array(ref MessagePackWriter w, ReadOnlySpan<float> values)
    {
        if (BitConverter.IsLittleEndian)
        {
            w.WriteBinary(MemoryMarshal.AsBytes(values));
            return;
        }

        var bytes = new byte[values.Length * sizeof(float)];
        for (var i = 0; i < values.Length; i++) BinaryPrimitives.WriteSingleLittleEndian(bytes.AsSpan(i * sizeof(float)), values[i]);
        w.WriteBinary(bytes);
    }

    public static float[] ReadFloat32Array(ref MessagePackReader r, MsgPackLimits l)
    {
        if (r.NextMessagePackType != MessagePackType.Binary) throw new WireFormatException("A float array is not a binary item.");
        var length = r.ReadBinHeader();
        if (length % sizeof(float) != 0) throw new WireFormatException("A float array is not a whole number of floats.");
        var count = length / sizeof(float);
        if (count > l.MaxItems) throw new WireFormatException("A float array is longer than the decode limit.");
        var bytes = r.ReadRaw(length).AsSpan();
        var values = new float[count];
        for (var i = 0; i < count; i++) values[i] = BinaryPrimitives.ReadSingleLittleEndian(bytes.Slice(i * sizeof(float), sizeof(float)));
        return values;
    }

    /// <summary>Skips one item, enforcing depth and length limits. Unknown fields go through here.</summary>
    public static void SkipValue(ref MessagePackReader r, MsgPackLimits l)
    {
        switch (r.NextMessagePackType)
        {
            case MessagePackType.Array:
                {
                    var count = ReadArrayStart(ref r, l);
                    for (var i = 0; i < count; i++) SkipValue(ref r, l);
                    Leave(l);
                    break;
                }

            case MessagePackType.Map:
                {
                    var count = ReadMapStart(ref r, l);
                    for (var i = 0; i < count; i++)
                    {
                        SkipValue(ref r, l);
                        SkipValue(ref r, l);
                    }

                    Leave(l);
                    break;
                }

            case MessagePackType.String:
                SkipString(ref r, l);
                break;
            case MessagePackType.Binary:
                if (r.ReadBinHeader() is var binLength && binLength > l.MaxStringBytes) throw new WireFormatException("A binary item is longer than the decode limit.");
                _ = r.ReadRaw(binLength);
                break;
            case MessagePackType.Extension:
                var (_, extLength) = r.ReadExtHeader();
                if (extLength > l.MaxStringBytes) throw new WireFormatException("An extension item is longer than the decode limit.");
                _ = r.ReadRaw(extLength);
                break;
            default:
                r.Skip();
                break;
        }
    }

    public static WireFormatException MissingField(string key) => new($"Payload has no '{key}'.");

    public static WireFormatException DuplicateKey(string key) => new($"Map key '{key}' appears twice.");

    public static WireFormatException UnknownEnum(string type, string value) => new($"'{value}' is not a known {type}.");

    private static void Enter(MsgPackLimits l, int count)
    {
        if (++l.Depth > l.MaxDepth) throw new WireFormatException("Data nests deeper than the decode limit.");
        if (count > l.MaxItems) throw new WireFormatException("A collection is longer than the decode limit.");
    }
}
