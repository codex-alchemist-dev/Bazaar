using System.Buffers.Binary;

namespace Bazaar.Server.DeviceEnrolment.Tpm;

/// <summary>A TPMT_PUBLIC for an ECC P-256 signing key (TPM 2.0 library part 2), parsed strictly. Nothing trails it.</summary>
internal sealed record TpmPublicArea(ushort NameAlg, uint ObjectAttributes, byte[] X, byte[] Y)
{
    public const ushort AlgEcc = 0x0023;
    public const ushort AlgSha256 = 0x000B;
    public const ushort CurveP256 = 0x0003;
    public const uint FixedTpm = 1u << 1;
    public const uint FixedParent = 1u << 4;
    public const uint SensitiveDataOrigin = 1u << 5;
    public const uint Sign = 1u << 18;
    public const uint Restricted = 1u << 16;
    public const uint Decrypt = 1u << 17;

    public static TpmPublicArea? Parse(ReadOnlySpan<byte> data)
    {
        var r = new TpmReader(data);
        if (!r.U16(out var type) || type != AlgEcc || !r.U16(out var nameAlg) || !r.U32(out var attrs) || !r.Sized(out _)
            || !r.U16(out var symmetric) || symmetric != 0x0010 || !r.U16(out var scheme))
        {
            return null;
        }

        // Scheme: null, or ECDSA with its hash algorithm.
        if (scheme == 0x0018)
        {
            if (!r.U16(out _))
            {
                return null;
            }
        }
        else if (scheme != 0x0010)
        {
            return null;
        }

        if (!r.U16(out var curve) || curve != CurveP256 || !r.U16(out var kdf) || kdf != 0x0010
            || !r.Sized(out var x) || !r.Sized(out var y) || x.Length != 32 || y.Length != 32 || !r.AtEnd)
        {
            return null;
        }

        return new TpmPublicArea(nameAlg, attrs, x, y);
    }
}

/// <summary>A TPMS_ATTEST of type certify, parsed strictly. Nothing trails it.</summary>
internal sealed record TpmCertifyInfo(byte[] ExtraData, byte[] AttestedName)
{
    public const uint Magic = 0xFF544347;
    public const ushort TypeCertify = 0x8017;

    public static TpmCertifyInfo? Parse(ReadOnlySpan<byte> data)
    {
        var r = new TpmReader(data);
        if (!r.U32(out var magic) || magic != Magic || !r.U16(out var type) || type != TypeCertify
            || !r.Sized(out _) || !r.Sized(out var extra) || !r.Skip(17 + 8) || !r.Sized(out var name) || !r.Sized(out _) || !r.AtEnd)
        {
            return null;
        }

        return new TpmCertifyInfo(extra, name);
    }
}

internal ref struct TpmReader(ReadOnlySpan<byte> data)
{
    private ReadOnlySpan<byte> _data = data;

    public readonly bool AtEnd => _data.IsEmpty;

    public bool U16(out ushort value)
    {
        value = 0;
        if (_data.Length < 2)
        {
            return false;
        }

        value = BinaryPrimitives.ReadUInt16BigEndian(_data);
        _data = _data[2..];
        return true;
    }

    public bool U32(out uint value)
    {
        value = 0;
        if (_data.Length < 4)
        {
            return false;
        }

        value = BinaryPrimitives.ReadUInt32BigEndian(_data);
        _data = _data[4..];
        return true;
    }

    public bool Skip(int count)
    {
        if (_data.Length < count)
        {
            return false;
        }

        _data = _data[count..];
        return true;
    }

    /// <summary>A TPM2B: a 16-bit length then that many bytes.</summary>
    public bool Sized(out byte[] value)
    {
        value = [];
        if (!U16(out var length) || _data.Length < length)
        {
            return false;
        }

        value = _data[..length].ToArray();
        _data = _data[length..];
        return true;
    }
}
