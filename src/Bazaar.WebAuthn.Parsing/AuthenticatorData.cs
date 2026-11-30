using System.Buffers.Binary;

namespace Bazaar.WebAuthn.Parsing;

/// <summary>
/// The fixed 37-byte head of WebAuthn authenticator data: the rp-id hash, the flags and the sign count. Bytes after it (attested
/// credential data, extensions) are ignored here. Pure: no I/O, no state.
/// </summary>
public readonly record struct AuthenticatorData(byte[] RpIdHash, byte Flags, uint SignCount)
{
    /// <summary>The length of the fixed head.</summary>
    public const int MinLength = 37;

    /// <summary>The longest authenticator data accepted. Assertions carry no attested credential data, so this is generous.</summary>
    public const int MaxLength = 1024;

    public bool UserPresent => (Flags & WebAuthnFlags.UserPresent) != 0;

    public bool UserVerified => (Flags & WebAuthnFlags.UserVerified) != 0;

    public bool BackupEligible => (Flags & WebAuthnFlags.BackupEligible) != 0;

    public bool BackupState => (Flags & WebAuthnFlags.BackupState) != 0;

    /// <summary>True for a synced (multi-device) credential: either backup flag is set.</summary>
    public bool Synced => (Flags & (WebAuthnFlags.BackupEligible | WebAuthnFlags.BackupState)) != 0;

    /// <summary>Parses the head. Returns false, with no partial result, for a length outside 37..1024 bytes.</summary>
    public static bool TryParse(ReadOnlySpan<byte> data, out AuthenticatorData parsed)
    {
        parsed = default;
        if (data.Length is < MinLength or > MaxLength)
        {
            return false;
        }

        parsed = new AuthenticatorData(data[..32].ToArray(), data[32], BinaryPrimitives.ReadUInt32BigEndian(data.Slice(33, 4)));
        return true;
    }
}
