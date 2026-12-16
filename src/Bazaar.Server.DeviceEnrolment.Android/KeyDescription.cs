using System.Formats.Asn1;

namespace Bazaar.Server.DeviceEnrolment.Android;

/// <summary>The fields of the hardware-enforced authorization list that the approval-key check reads (AOSP key attestation schema).</summary>
internal sealed class AuthorizationList
{
    public const int PurposeSign = 2;
    public const int AlgorithmEc = 3;
    public const int DigestSha256 = 4;
    public const int OriginGenerated = 0;
    public const int AuthFingerprint = 2;
    public const int AuthFace = 8;
    public const int BootVerified = 0;

    public HashSet<int> Purposes { get; } = [];
    public HashSet<int> Digests { get; } = [];
    public int? Algorithm { get; set; }
    public int? KeySize { get; set; }
    public int? Origin { get; set; }
    public bool NoAuthRequired { get; set; }
    public int? UserAuthType { get; set; }
    public int? AuthTimeout { get; set; }
    public bool? DeviceLocked { get; set; }
    public int? VerifiedBootState { get; set; }

    // Explicit context tags of the AuthorizationList SEQUENCE.
    private const int _purpose = 1;
    private const int _algorithm = 2;
    private const int _keySize = 3;
    private const int _digest = 5;
    private const int _noAuthRequired = 503;
    private const int _userAuthType = 504;
    private const int _authTimeout = 505;
    private const int _origin = 702;
    private const int _rootOfTrust = 704;

    public static AuthorizationList Parse(AsnReader reader)
    {
        var list = new AuthorizationList();
        var sequence = reader.ReadSequence();
        while (sequence.HasData)
        {
            var tag = sequence.PeekTag();
            if (tag.TagClass != TagClass.ContextSpecific)
            {
                throw new AsnContentException("Unexpected tag in the authorization list.");
            }

            var inner = sequence.ReadSequence(tag);
            switch (tag.TagValue)
            {
                case _purpose:
                    foreach (var value in ReadIntegerSet(inner))
                    {
                        list.Purposes.Add(value);
                    }

                    break;
                case _algorithm:
                    list.Algorithm = ReadInt(inner);
                    break;
                case _keySize:
                    list.KeySize = ReadInt(inner);
                    break;
                case _digest:
                    foreach (var value in ReadIntegerSet(inner))
                    {
                        list.Digests.Add(value);
                    }

                    break;
                case _noAuthRequired:
                    list.NoAuthRequired = true;
                    break;
                case _userAuthType:
                    list.UserAuthType = ReadInt(inner);
                    break;
                case _authTimeout:
                    list.AuthTimeout = ReadInt(inner);
                    break;
                case _origin:
                    list.Origin = ReadInt(inner);
                    break;
                case _rootOfTrust:
                    var root = inner.ReadSequence();
                    root.ReadOctetString();
                    list.DeviceLocked = root.ReadBoolean();
                    list.VerifiedBootState = (int)root.ReadEnumeratedValue<BootState>();
                    break;
                default:
                    break;
            }
        }

        return list;
    }

    private static int ReadInt(AsnReader reader) => (int)reader.ReadInteger();

    private static List<int> ReadIntegerSet(AsnReader reader)
    {
        var values = new List<int>();
        var set = reader.ReadSetOf();
        while (set.HasData)
        {
            values.Add((int)set.ReadInteger());
        }

        return values;
    }

    private enum BootState
    {
        Verified = 0,
        SelfSigned = 1,
        Unverified = 2,
        Failed = 3,
    }
}

/// <summary>The key description extension of an Android attestation leaf (AOSP schema, versions 1 to 400): levels, challenge and both lists.</summary>
internal sealed class KeyDescription
{
    public int AttestationSecurityLevel { get; private init; }
    public int KeyMintSecurityLevel { get; private init; }
    public byte[] Challenge { get; private init; } = [];
    public AuthorizationList Hardware { get; private init; } = new();

    public static KeyDescription? Parse(byte[] der)
    {
        var sequence = new AsnReader(der, AsnEncodingRules.DER).ReadSequence();
        sequence.ReadInteger();
        var attestationLevel = (int)sequence.ReadEnumeratedValue<SecurityLevel>();
        sequence.ReadInteger();
        var keyMintLevel = (int)sequence.ReadEnumeratedValue<SecurityLevel>();
        var challenge = sequence.ReadOctetString();
        sequence.ReadOctetString();
        AuthorizationList.Parse(sequence);
        var hardware = AuthorizationList.Parse(sequence);
        return new KeyDescription
        {
            AttestationSecurityLevel = attestationLevel,
            KeyMintSecurityLevel = keyMintLevel,
            Challenge = challenge,
            Hardware = hardware,
        };
    }

    private enum SecurityLevel
    {
        Software = 0,
        TrustedEnvironment = 1,
        StrongBox = 2,
    }
}
