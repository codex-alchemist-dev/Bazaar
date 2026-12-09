using System.Text;
using Bazaar.WebAuthn.Parsing;

namespace Bazaar.WebAuthn.Parsing.Tests;

public class AuthenticatorDataTests
{
    private static byte[] Head(byte flags, uint count = 7, int length = 37)
    {
        var data = new byte[length];
        for (var i = 0; i < 32; i++)
            data[i] = (byte)i;
        data[32] = flags;
        data[33] = (byte)(count >> 24);
        data[34] = (byte)(count >> 16);
        data[35] = (byte)(count >> 8);
        data[36] = (byte)count;
        return data;
    }

    [Fact]
    public void Parses_the_fixed_head_and_reads_flags_and_sign_count()
    {
        Assert.True(AuthenticatorData.TryParse(Head(WebAuthnFlags.UserPresent | WebAuthnFlags.UserVerified, count: 0x01020304), out var parsed));

        Assert.Equal(32, parsed.RpIdHash.Length);
        Assert.Equal((byte)31, parsed.RpIdHash[31]);
        Assert.True(parsed.UserPresent);
        Assert.True(parsed.UserVerified);
        Assert.False(parsed.Synced);
        Assert.Equal(0x01020304u, parsed.SignCount);
    }

    [Fact]
    public void Ignores_bytes_after_the_head()
    {
        Assert.True(AuthenticatorData.TryParse(Head(0x41, length: 200), out var parsed));
        Assert.True(parsed.UserPresent);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(36)]
    [InlineData(AuthenticatorData.MaxLength + 1)]
    [InlineData(5000)]
    public void Rejects_truncated_and_oversized_authenticator_data(int length)
    {
        Assert.False(AuthenticatorData.TryParse(new byte[length], out _));
    }

    [Theory]
    [InlineData(WebAuthnFlags.BackupEligible)]
    [InlineData(WebAuthnFlags.BackupState)]
    [InlineData(WebAuthnFlags.BackupEligible | WebAuthnFlags.BackupState)]
    public void Any_backup_flag_marks_the_credential_as_synced(byte flags)
    {
        Assert.True(AuthenticatorData.TryParse(Head(flags), out var parsed));
        Assert.True(parsed.Synced);
    }
}

public class ClientDataTests
{
    // 32 bytes of challenge, base64url without padding (43 characters).
    private const string _challenge = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8";

    private static byte[] Json(string text) => Encoding.UTF8.GetBytes(text);

    private static string Valid(string extra = "") =>
        $$"""{"type":"webauthn.get","challenge":"{{_challenge}}","origin":"https://login.example.test"{{extra}}}""";

    [Fact]
    public void Parses_a_well_formed_client_data()
    {
        Assert.True(WebAuthnClientData.TryParse(Json(Valid()), out var data));

        Assert.NotNull(data);
        Assert.Equal("webauthn.get", data.Type);
        Assert.Equal("https://login.example.test", data.Origin);
        Assert.Equal(32, data.Challenge.Length);
    }

    [Fact]
    public void A_false_cross_origin_flag_is_accepted()
    {
        Assert.True(WebAuthnClientData.TryParse(Json(Valid(",\"crossOrigin\":false")), out _));
    }

    [Theory]
    [InlineData(",\"crossOrigin\":true")]
    [InlineData(",\"crossOrigin\":\"false\"")]
    [InlineData(",\"crossOrigin\":null")]
    public void A_cross_origin_or_mistyped_flag_is_refused(string extra)
    {
        Assert.False(WebAuthnClientData.TryParse(Json(Valid(extra)), out _));
    }

    [Theory]
    [InlineData("""{"challenge":"AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8","origin":"https://a.example"}""")]
    [InlineData("""{"type":"webauthn.get","origin":"https://a.example"}""")]
    [InlineData("""{"type":"webauthn.get","challenge":"AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8"}""")]
    [InlineData("""{"type":1,"challenge":"AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8","origin":"https://a.example"}""")]
    [InlineData("""{"type":"","challenge":"AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8","origin":"https://a.example"}""")]
    [InlineData("[1,2]")]
    [InlineData("not json")]
    public void A_missing_or_mistyped_member_is_refused(string text)
    {
        Assert.False(WebAuthnClientData.TryParse(Json(text), out _));
    }

    [Fact]
    public void Refuses_empty_and_oversized_client_data()
    {
        Assert.False(WebAuthnClientData.TryParse(ReadOnlySpan<byte>.Empty, out _));
        Assert.False(WebAuthnClientData.TryParse(new byte[WebAuthnClientData.MaxLength + 1], out _));
    }

    [Fact]
    public void Refuses_comments_and_deep_nesting()
    {
        Assert.False(WebAuthnClientData.TryParse(Json("/*c*/" + Valid()), out _));
        Assert.False(WebAuthnClientData.TryParse(Json(Valid(",\"x\":[[[[[1]]]]]")), out _));
    }

    [Theory]
    [InlineData("!!!!")]
    [InlineData("AAEC")]
    public void Refuses_a_challenge_that_is_not_base64url_or_is_outside_16_to_64_bytes(string challenge)
    {
        var text = $$"""{"type":"webauthn.get","challenge":"{{challenge}}","origin":"https://a.example"}""";
        Assert.False(WebAuthnClientData.TryParse(Json(text), out _));
    }
}

public class WebAuthnPolicyTests
{
    private static AuthenticatorData Flags(byte flags) => new(new byte[32], flags, 0);

    /// <summary>Sign-in: synced passkeys allowed, backup-flag consistency required.</summary>
    private static readonly WebAuthnPolicy _signIn = new()
    {
        AllowSyncedCredentials = true,
        RequireBackupFlagConsistency = true,
        IsOriginAllowed = origin => origin == "https://login.example.test",
    };

    /// <summary>_biometric: synced credentials refused, only the bazaar-device origin for device "dev-1".</summary>
    private static readonly WebAuthnPolicy _biometric = new()
    {
        AllowSyncedCredentials = false,
        RequireBackupFlagConsistency = true,
        IsOriginAllowed = origin => origin == "bazaar-device:dev-1",
    };

    [Fact]
    public void Sign_in_policy_accepts_a_synced_credential_with_a_consistent_flag_set()
    {
        Assert.Equal(BackupFlagResult.Accepted, WebAuthnBackupFlags.Evaluate(Flags(WebAuthnFlags.BackupEligible | WebAuthnFlags.BackupState), _signIn));
        Assert.Equal(BackupFlagResult.Accepted, WebAuthnBackupFlags.Evaluate(Flags(WebAuthnFlags.BackupEligible), _signIn));
    }

    [Fact]
    public void Sign_in_policy_still_refuses_backup_state_without_backup_eligible()
    {
        Assert.Equal(BackupFlagResult.InconsistentBackupFlags, WebAuthnBackupFlags.Evaluate(Flags(WebAuthnFlags.BackupState), _signIn));
    }

    [Fact]
    public void Sign_in_policy_accepts_the_operator_origin_only()
    {
        Assert.True(_signIn.IsOriginAllowed("https://login.example.test"));
        Assert.False(_signIn.IsOriginAllowed("bazaar-device:dev-1"));
        Assert.False(_signIn.IsOriginAllowed(null));
    }

    [Theory]
    [InlineData(WebAuthnFlags.BackupEligible)]
    [InlineData(WebAuthnFlags.BackupState)]
    [InlineData(WebAuthnFlags.BackupEligible | WebAuthnFlags.BackupState)]
    public void Biometric_policy_refuses_every_synced_credential(byte flags)
    {
        Assert.Equal(BackupFlagResult.SyncedNotAllowed, WebAuthnBackupFlags.Evaluate(Flags(flags), _biometric));
    }

    [Fact]
    public void Biometric_policy_accepts_a_single_device_credential()
    {
        Assert.Equal(BackupFlagResult.Accepted, WebAuthnBackupFlags.Evaluate(Flags(0), _biometric));
    }

    [Fact]
    public void Backup_flag_rule_is_enforced_when_the_policy_asks_for_it()
    {
        var strict = _biometric with { AllowSyncedCredentials = true };
        Assert.Equal(BackupFlagResult.InconsistentBackupFlags, WebAuthnBackupFlags.Evaluate(Flags(WebAuthnFlags.BackupState), strict));
        Assert.Equal(BackupFlagResult.Accepted, WebAuthnBackupFlags.Evaluate(Flags(WebAuthnFlags.BackupEligible), strict));
    }

    [Fact]
    public void Backup_flag_rule_is_skipped_when_the_policy_turns_it_off()
    {
        var lenient = _signIn with { RequireBackupFlagConsistency = false };
        Assert.Equal(BackupFlagResult.Accepted, WebAuthnBackupFlags.Evaluate(Flags(WebAuthnFlags.BackupState), lenient));
    }

    [Fact]
    public void Biometric_origin_is_the_device_origin_not_an_operator_list()
    {
        Assert.True(_biometric.IsOriginAllowed("bazaar-device:dev-1"));
        Assert.False(_biometric.IsOriginAllowed("bazaar-device:dev-2"));
        Assert.False(_biometric.IsOriginAllowed("https://login.example.test"));
    }
}
