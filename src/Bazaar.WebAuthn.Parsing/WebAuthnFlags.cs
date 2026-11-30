namespace Bazaar.WebAuthn.Parsing;

/// <summary>The flag bits of WebAuthn authenticator data (W3C WebAuthn section 6.1).</summary>
public static class WebAuthnFlags
{
    public const byte UserPresent = 0x01;
    public const byte UserVerified = 0x04;
    public const byte BackupEligible = 0x08;
    public const byte BackupState = 0x10;
    public const byte AttestedCredentialData = 0x40;
    public const byte Extensions = 0x80;
}
