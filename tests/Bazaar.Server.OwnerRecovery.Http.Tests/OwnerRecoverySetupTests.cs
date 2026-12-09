using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Bazaar.Approvals;
using Bazaar.Server.Biometric;
using Bazaar.Server.Components.Backup.Recovery;

namespace Bazaar.Server.OwnerRecovery.Http.Tests;

/// <summary>The owner setup routes (doc 48 section 7a, PROPOSED): backup owner key registration and quorum setup.</summary>
public sealed partial class OwnerRecoveryRouteTests
{
    private const string _pass1 = "correct horse battery staple one";
    private const string _pass2 = "correct horse battery staple two";
    private const string _pass3 = "correct horse battery staple three";

    private static object Approval() => new
    {
        approvalId = Guid.NewGuid(),
        nonce = Convert.ToBase64String(new byte[16]),
        issuedAt = _now,
        expiresAt = _now.AddMinutes(2),
        signature = Convert.ToBase64String([1, 2, 3]),
        biometric = new { version = 1, credentialId = Convert.ToBase64String([1]), authenticatorData = Convert.ToBase64String([2]), clientDataJson = Convert.ToBase64String([3]), signature = Convert.ToBase64String([4]) },
    };

    private static Dictionary<string, object?> WithApproval(Dictionary<string, object?> body)
    {
        foreach (var p in Approval().GetType().GetProperties())
        {
            body[p.Name] = p.GetValue(Approval());
        }

        return body;
    }

    private static Dictionary<string, object?> MemberBody(string memberId, SoftKey key) =>
        WithApproval(new() { ["memberId"] = memberId, ["credentialId"] = Convert.ToBase64String(key.CredentialId), ["coseKey"] = Convert.ToBase64String(key.Credential.CoseKey) });

    private static Dictionary<string, object?> SetupBody(params (string Id, string Pass)[] members) =>
        WithApproval(new() { ["members"] = members.Select(m => new { memberId = m.Id, passphrase = m.Pass }).ToArray() });

    private static object[] AllThree() => [SetupBody(("bo1", _pass1), ("bo2", _pass2), ("bo3", _pass3))];

    private static async Task<OwnerRecoverySetupReplyDto> SetupReplyAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync(OwnerRecoveryJsonContext.Default.OwnerRecoverySetupReplyDto, Ct))!;

    private sealed class FixedSource(QuorumSettings settings) : IQuorumSettingsSource
    {
        public ValueTask<QuorumSettings> GetAsync(CancellationToken ct = default) => ValueTask.FromResult(settings);
    }

    [Fact]
    public async Task Setup_routes_refuse_a_caller_who_is_not_the_owner()
    {
        await using var rig = await StartedAsync(new Rig());
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.PostAsync(OwnerRecoveryRoutes.Setup, AllThree()[0], "coworker")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await rig.PostAsync(OwnerRecoveryRoutes.Members, MemberBody("bo9", new SoftKey(9)), "coworker")).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await rig.PostAsync(OwnerRecoveryRoutes.Setup, AllThree()[0])).StatusCode);
        Assert.Null(rig.Members.Saved);
    }

    [Fact]
    public async Task Setup_routes_answer_503_without_the_verifiers()
    {
        await using var rig = await StartedAsync(new Rig { WithVerifiers = false });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await rig.PostAsync(OwnerRecoveryRoutes.Setup, AllThree()[0], "owner")).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await rig.PostAsync(OwnerRecoveryRoutes.Members, MemberBody("bo9", new SoftKey(9)), "owner")).StatusCode);
    }

    [Fact]
    public async Task A_bad_biometric_or_signature_refuses_both_routes_and_changes_nothing()
    {
        await using (var rig = await StartedAsync(new Rig(biometric: BiometricVerdict.ChallengeMismatch)))
        {
            var setup = await rig.PostAsync(OwnerRecoveryRoutes.Setup, AllThree()[0], "owner");
            Assert.Equal(HttpStatusCode.Forbidden, setup.StatusCode);
            Assert.Equal("biometric_refused", (await Body(setup)).Reason);
            Assert.True(rig.Biometric.HighRisk);
            Assert.Equal(HttpStatusCode.Forbidden, (await rig.PostAsync(OwnerRecoveryRoutes.Members, MemberBody("bo9", new SoftKey(9)), "owner")).StatusCode);
            Assert.Null(rig.Members.Saved);
            Assert.Empty(await rig.Members.CredentialsAsync("bo9", Ct));
        }

        await using var badSignature = await StartedAsync(new Rig(signature: OwnerSignatureVerdict.BadSignature));
        Assert.Equal("approval_refused", (await Body(await badSignature.PostAsync(OwnerRecoveryRoutes.Setup, AllThree()[0], "owner"))).Reason);
        Assert.Equal(HttpStatusCode.Forbidden, (await badSignature.PostAsync(OwnerRecoveryRoutes.Members, MemberBody("bo9", new SoftKey(9)), "owner")).StatusCode);
        Assert.Equal(0, badSignature.Biometric.Calls);
    }

    [Fact]
    public async Task The_signed_payloads_carry_the_new_action_names_and_bound_hashes()
    {
        await using var rig = await StartedAsync(new Rig());
        var key = new SoftKey(9);
        Assert.Equal(HttpStatusCode.OK, (await rig.PostAsync(OwnerRecoveryRoutes.Members, MemberBody("bo9", key), "owner")).StatusCode);
        var member = rig.Signature.Seen[^1];
        Assert.Equal("owner_recovery.member", member.Action);
        Assert.Equal(OwnerRecoveryMember.ArgsHash("bo9", key.CredentialId, key.Credential.CoseKey), member.ArgsHash);
        Assert.NotEqual(OwnerRecoveryMember.ArgsHash("bo8", key.CredentialId, key.Credential.CoseKey), member.ArgsHash);

        Assert.Equal(HttpStatusCode.OK, (await rig.PostAsync(OwnerRecoveryRoutes.Setup, AllThree()[0], "owner")).StatusCode);
        var setup = rig.Signature.Seen[^1];
        Assert.Equal("owner_recovery.setup", setup.Action);
        Assert.Equal(OwnerRecoverySetup.ArgsHash(["bo3", "bo1", "bo2"]), setup.ArgsHash);
        Assert.Equal(_owner, setup.HumanId);
    }

    [Fact]
    public async Task Member_registration_is_idempotent_and_refuses_a_credential_held_by_another_member()
    {
        await using var rig = await StartedAsync(new Rig());
        var key = new SoftKey(9);
        var first = await rig.PostAsync(OwnerRecoveryRoutes.Members, MemberBody("bo9", key), "owner");
        Assert.Equal("registered", (await Body(first)).Reason);
        var again = await rig.PostAsync(OwnerRecoveryRoutes.Members, MemberBody("bo9", key), "owner");
        Assert.Equal(HttpStatusCode.OK, again.StatusCode);
        Assert.Equal("already_registered", (await Body(again)).Reason);
        Assert.Single(await rig.Members.CredentialsAsync("bo9", Ct));

        var stolen = await rig.PostAsync(OwnerRecoveryRoutes.Members, MemberBody("bo8", key), "owner");
        Assert.Equal(HttpStatusCode.Conflict, stolen.StatusCode);
        Assert.Equal("credential_in_use", (await Body(stolen)).Reason);
        Assert.Empty(await rig.Members.CredentialsAsync("bo8", Ct));

        // The same credential id with another public key is refused rather than replaced.
        var other = new SoftKey(9);
        Assert.Equal("credential_mismatch", (await Body(await rig.PostAsync(OwnerRecoveryRoutes.Members, MemberBody("bo9", other), "owner"))).Reason);
    }

    [Fact]
    public async Task Member_registration_validates_ids_and_sizes()
    {
        await using var rig = await StartedAsync(new Rig());
        var key = new SoftKey(9);
        foreach (var bad in new[]
        {
            WithApproval(new() { ["memberId"] = "has space", ["credentialId"] = "AQID", ["coseKey"] = "AQID" }),
            WithApproval(new() { ["memberId"] = new string('a', 129), ["credentialId"] = "AQID", ["coseKey"] = "AQID" }),
            WithApproval(new() { ["memberId"] = "bo9", ["credentialId"] = "not base64!", ["coseKey"] = "AQID" }),
            WithApproval(new() { ["memberId"] = "bo9", ["credentialId"] = Convert.ToBase64String(new byte[1025]), ["coseKey"] = "AQID" }),
            WithApproval(new() { ["memberId"] = "bo9", ["credentialId"] = "AQID", ["coseKey"] = Convert.ToBase64String(new byte[513]) }),
            WithApproval(new() { ["memberId"] = "bo9", ["credentialId"] = string.Empty, ["coseKey"] = "AQID" }),
        })
        {
            Assert.Equal(HttpStatusCode.BadRequest, (await rig.PostAsync(OwnerRecoveryRoutes.Members, bad, "owner")).StatusCode);
        }

        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await rig.PostAsync(OwnerRecoveryRoutes.Members, "{\"memberId\":\"" + new string('a', 40_000) + "\"}", "owner")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await rig.PostAsync(OwnerRecoveryRoutes.Members, MemberBody("bo9", key), "owner")).StatusCode);
    }

    [Fact]
    public async Task Member_registration_is_refused_while_a_case_is_open()
    {
        await using var rig = await StartedAsync(new Rig());
        await rig.InitiateAsync();
        var reply = await rig.PostAsync(OwnerRecoveryRoutes.Members, MemberBody("bo9", new SoftKey(9)), "owner");
        Assert.Equal(HttpStatusCode.Conflict, reply.StatusCode);
        Assert.Empty(await rig.Members.CredentialsAsync("bo9", Ct));
    }

    [Fact]
    public async Task Setup_with_the_wrong_member_count_is_refused()
    {
        await using var rig = await StartedAsync(new Rig());
        var reply = await rig.PostAsync(OwnerRecoveryRoutes.Setup, SetupBody(("bo1", _pass1), ("bo2", _pass2)), "owner");
        Assert.Equal(HttpStatusCode.BadRequest, reply.StatusCode);
        Assert.Equal("member_count", (await Body(reply)).Reason);
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.PostAsync(OwnerRecoveryRoutes.Setup, SetupBody(("bo1", _pass1), ("bo2", _pass2), ("bo3", _pass3), ("bo4", _pass1)), "owner")).StatusCode);
        Assert.Null(rig.Members.Saved);
    }

    [Fact]
    public async Task Setup_validates_members_and_passphrases()
    {
        await using var rig = await StartedAsync(new Rig());
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.PostAsync(OwnerRecoveryRoutes.Setup, SetupBody(("bo1", _pass1), ("bo1", _pass2), ("bo3", _pass3)), "owner")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.PostAsync(OwnerRecoveryRoutes.Setup, SetupBody(("bo1", "short"), ("bo2", _pass2), ("bo3", _pass3)), "owner")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.PostAsync(OwnerRecoveryRoutes.Setup, SetupBody(("bad id", _pass1), ("bo2", _pass2), ("bo3", _pass3)), "owner")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await rig.PostAsync(OwnerRecoveryRoutes.Setup, WithApproval(new() { ["members"] = Array.Empty<object>() }), "owner")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await rig.PostAsync(OwnerRecoveryRoutes.Setup, SetupBody(("bo1", _pass1), ("bo2", _pass2), ("ghost", _pass3)), "owner")).StatusCode);
        Assert.Null(rig.Members.Saved);
    }

    [Fact]
    public async Task Setup_returns_n_envelopes_that_open_and_any_k_recover_the_secret_path()
    {
        await using var rig = await StartedAsync(new Rig());
        var reply = await rig.PostAsync(OwnerRecoveryRoutes.Setup, AllThree()[0], "owner");
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        Assert.Equal("no-store", reply.Headers.CacheControl?.ToString());
        var body = await SetupReplyAsync(reply);
        Assert.Equal((3, 2, 72), (body.BackupOwnerCount, body.Threshold, body.RecoveryTimeLockHours));
        Assert.Equal(3, body.Envelopes.Length);
        Assert.Equal(64, body.KeyCheck.Length);
        Assert.Equal(2, rig.Members.Saved!.Threshold);
        Assert.Equal(["bo1", "bo2", "bo3"], rig.Members.SavedMembers);

        var passphrases = new Dictionary<string, string> { ["bo1"] = _pass1, ["bo2"] = _pass2, ["bo3"] = _pass3 };
        var opened = body.Envelopes.ToDictionary(e => e.MemberId, e => ShareEnvelope.Open(Convert.FromBase64String(e.Envelope), e.MemberId, passphrases[e.MemberId]));
        Assert.All(opened.Values, o => Assert.Equal(body.KeyCheck, Convert.ToHexStringLower(o.KeyCheck)));
        Assert.All(opened.Values, o => Assert.Equal(2, o.Threshold));

        // A passphrase of another member, or another member's id, does not open an envelope.
        var first = body.Envelopes[0];
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => ShareEnvelope.Open(Convert.FromBase64String(first.Envelope), first.MemberId, _pass3));
        Assert.ThrowsAny<System.Security.Cryptography.CryptographicException>(() => ShareEnvelope.Open(Convert.FromBase64String(first.Envelope), "bo3", passphrases[first.MemberId]));

        var keyCheck = Convert.FromHexString(body.KeyCheck);
        var secrets = new[] { ("bo1", "bo2"), ("bo1", "bo3"), ("bo2", "bo3") }
            .Select(pair => ShamirSecretSharing.Combine([opened[pair.Item1].Share, opened[pair.Item2].Share], 2, keyCheck))
            .ToArray();
        Assert.Equal(32, secrets[0].Length);
        Assert.All(secrets, s => Assert.Equal(secrets[0], s));
        Assert.ThrowsAny<Exception>(() => ShamirSecretSharing.Combine([opened["bo1"].Share], 2, keyCheck));
    }

    [Fact]
    public async Task Setup_gives_fresh_shares_each_time_and_keeps_no_envelope()
    {
        await using var rig = await StartedAsync(new Rig());
        var a = await SetupReplyAsync(await rig.PostAsync(OwnerRecoveryRoutes.Setup, AllThree()[0], "owner"));
        var b = await SetupReplyAsync(await rig.PostAsync(OwnerRecoveryRoutes.Setup, AllThree()[0], "owner"));
        Assert.NotEqual(a.KeyCheck, b.KeyCheck);
        Assert.NotEqual(a.Envelopes[0].Envelope, b.Envelopes[0].Envelope);
    }

    [Fact]
    public async Task Setup_is_refused_while_a_case_is_open()
    {
        await using var rig = await StartedAsync(new Rig());
        await rig.InitiateAsync();
        var reply = await rig.PostAsync(OwnerRecoveryRoutes.Setup, AllThree()[0], "owner");
        Assert.Equal(HttpStatusCode.Conflict, reply.StatusCode);
        Assert.Equal("case_open", (await Body(reply)).Reason);
        Assert.Null(rig.Members.Saved);
    }

    [Fact]
    public async Task Nothing_secret_appears_in_a_response_or_a_log()
    {
        await using var rig = await StartedAsync(new Rig());
        var requestBody = AllThree()[0];
        var reply = await rig.PostAsync(OwnerRecoveryRoutes.Setup, requestBody, "owner");
        var text = await reply.Content.ReadAsStringAsync(Ct);
        var body = JsonSerializer.Deserialize(text, OwnerRecoveryJsonContext.Default.OwnerRecoverySetupReplyDto)!;
        foreach (var pass in new[] { _pass1, _pass2, _pass3 })
        {
            Assert.DoesNotContain(pass, text, StringComparison.Ordinal);
        }

        // Failed requests echo no passphrase either.
        var failed = await (await rig.PostAsync(OwnerRecoveryRoutes.Setup, SetupBody(("bo1", _pass1), ("bo2", _pass2)), "owner")).Content.ReadAsStringAsync(Ct);
        Assert.DoesNotContain(_pass1, failed, StringComparison.Ordinal);

        var passphrases = new Dictionary<string, string> { ["bo1"] = _pass1, ["bo2"] = _pass2, ["bo3"] = _pass3 };
        var opened = body.Envelopes.ToDictionary(e => e.MemberId, e => ShareEnvelope.Open(Convert.FromBase64String(e.Envelope), e.MemberId, passphrases[e.MemberId]));
        var secret = ShamirSecretSharing.Combine([opened["bo1"].Share, opened["bo2"].Share], 2, Convert.FromHexString(body.KeyCheck));
        var logs = string.Join('\n', rig.Logs.Lines);
        Assert.NotEmpty(logs);
        foreach (var forbidden in new[] { _pass1, _pass2, _pass3, body.KeyCheck, Convert.ToHexStringLower(secret), Convert.ToBase64String(secret), body.Envelopes[0].Envelope, Convert.ToBase64String(opened["bo1"].Share.Value) })
        {
            Assert.DoesNotContain(forbidden, logs, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task Setup_takes_the_quorum_from_the_settings_source_when_nothing_is_saved()
    {
        await using var rig = await StartedAsync(new Rig { Source = new FixedSource(new QuorumSettings { BackupOwnerCount = 2, Threshold = 2, RecoveryTimeLockHours = 48 }) });
        rig.Members.NoSavedQuorum = true;
        var reply = await rig.PostAsync(OwnerRecoveryRoutes.Setup, SetupBody(("bo1", _pass1), ("bo2", _pass2)), "owner");
        Assert.Equal(HttpStatusCode.OK, reply.StatusCode);
        var body = await SetupReplyAsync(reply);
        Assert.Equal((2, 2, 48), (body.BackupOwnerCount, body.Threshold, body.RecoveryTimeLockHours));
        Assert.Equal(TimeSpan.FromHours(48), rig.Members.Saved!.RecoveryTimeLock);
    }

    [Fact]
    public async Task Setup_applies_the_floors_to_the_settings_source()
    {
        await using var rig = await StartedAsync(new Rig { Source = new FixedSource(new QuorumSettings { BackupOwnerCount = 3, Threshold = 1 }) });
        rig.Members.NoSavedQuorum = true;
        var reply = await rig.PostAsync(OwnerRecoveryRoutes.Setup, AllThree()[0], "owner");
        Assert.Equal(HttpStatusCode.Conflict, reply.StatusCode);
        Assert.Equal("policy_invalid", (await Body(reply)).Reason);
        Assert.Null(rig.Members.Saved);
    }

    [Fact]
    public async Task Initiate_reads_the_policy_from_the_source_when_no_quorum_is_saved()
    {
        await using var rig = await StartedAsync(new Rig { Source = new FixedSource(new QuorumSettings { BackupOwnerCount = 3, Threshold = 3 }) });
        rig.Members.NoSavedQuorum = true;
        var caseId = await rig.InitiateAsync();
        Assert.Equal(3, rig.Cases.Find(caseId)!.Policy.Threshold);
    }
}
