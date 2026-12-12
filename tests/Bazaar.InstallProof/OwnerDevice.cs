using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Bazaar.Approvals;
using Bazaar.Contracts.Approvals;
using Bazaar.Contracts.Git;
using Bazaar.Server.Security.Approvals;
using Bazaar.Server.TalentPool.Component;
using Npgsql;

namespace Bazaar.InstallProof;

/// <summary>
/// The owner's approval device, in software. The enrolment ceremony (doc 32 section 5b) wants a hardware-attested key and a biometric credential, which a cloud
/// machine does not have, so this writes the device row and the public key straight into <c>approval_key</c> (the stand-in is named in tests/Bazaar.EndToEnd.Tests/GAPS.md)
/// and signs with the matching private key. Everything after that is the real server path: the real routes, the real verifier, the real nonce store.
/// </summary>
public sealed class OwnerDevice
{
    private readonly ECDsa _key;

    private OwnerDevice(ECDsa key, Guid humanId, Guid deviceId)
    {
        _key = key;
        HumanId = humanId;
        DeviceId = deviceId;
    }

    public Guid HumanId { get; }

    public Guid DeviceId { get; }

    /// <summary>Loads the device kept in <paramref name="keyFile"/>, or makes it and enrols it for the install's one owner.</summary>
    public static async Task<OwnerDevice> EnsureAsync(NpgsqlDataSource db, string keyFile, CancellationToken ct)
    {
        await using var ownerCmd = db.CreateCommand("SELECT id FROM human WHERE role = 'owner' AND status = 'active' LIMIT 1");
        var human = (Guid)(await ownerCmd.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("The install has no owner."));
        if (File.Exists(keyFile))
        {
            var lines = await File.ReadAllLinesAsync(keyFile, ct);
            var loaded = ECDsa.Create();
            loaded.ImportPkcs8PrivateKey(Convert.FromBase64String(lines[1]), out _);
            return new OwnerDevice(loaded, human, Guid.Parse(lines[0]));
        }

        var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var device = Guid.CreateVersion7();
        await File.WriteAllLinesAsync(keyFile, [device.ToString("D"), Convert.ToBase64String(key.ExportPkcs8PrivateKey())], ct);
        await using var batch = db.CreateBatch();
        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO device (id, human_id, label, class) VALUES ($1, $2, 'proof-software-device', 'other')")
        { Parameters = { new() { Value = device }, new() { Value = human } } });
        batch.BatchCommands.Add(new NpgsqlBatchCommand("INSERT INTO approval_key (id, human_id, device_id, public_key) VALUES ($1, $2, $3, $4)")
        { Parameters = { new() { Value = Guid.CreateVersion7() }, new() { Value = human }, new() { Value = device }, new() { Value = key.ExportSubjectPublicKeyInfo() } } });
        await batch.ExecuteNonQueryAsync(ct);
        return new OwnerDevice(key, human, device);
    }

    /// <summary>Signs one owner action: the payload as doc 32 section 5a lays it out, valid for five minutes, with a fresh nonce.</summary>
    public (OwnerPayload Payload, byte[] Signature) Sign(string action, byte[] argsHash, string? headSha = null)
    {
        var now = DateTimeOffset.UtcNow;
        var payload = new OwnerPayload(action, Guid.NewGuid(), argsHash, headSha, HumanId, DeviceId.ToString("D"), now, now.AddMinutes(5), RandomNumberGenerator.GetBytes(OwnerSignedPayload.NonceLength));
        var message = OwnerSignedPayload.Build(payload);
        return (payload, _key.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation));
    }

    /// <summary>Approves one pending approval card (a push, for example) with the device key and posts the decision. Returns the HTTP status.</summary>
    public async Task<int> ApproveAsync(HttpClient http, ApprovalCardDto card, CancellationToken ct)
    {
        var message = ApprovalSignature.Message(card.ApprovalId, Bazaar.Server.Security.Approvals.ApprovalDecision.Approve, Convert.FromHexString(card.PayloadHash), card.ExpiresAt, DeviceId.ToString("D"));
        var signature = _key.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var dto = new ApprovalDecisionDto(card.ApprovalId, ApprovalDecisionKind.ApproveOnce, DeviceId.ToString("D"), Convert.ToBase64String(signature), DateTimeOffset.UtcNow);
        using var response = await http.PostAsJsonAsync(ApprovalRoutes.Decision(card.ApprovalId), dto, ct);
        return (int)response.StatusCode;
    }

    /// <summary>Signs the owner's squash merge of one pull request (doc 21, owner-signed merge) and posts it to the neutral merge route. Returns the HTTP status and body.</summary>
    public async Task<(int Status, string Body)> MergeAsync(HttpClient http, string provider, string owner, string repo, long number, string headSha, string title, string signOff, CancellationToken ct)
    {
        var args = GitMergeArgsHash.Compute(provider, owner + "/" + repo, number, headSha, title, signOff);
        var (p, sig) = Sign(GitMergeArgsHash.Action, args, headSha);
        var approval = new GitOwnerApprovalDto(p.Action, p.ApprovalId, Convert.ToBase64String(p.ArgsHash), p.HeadSha, p.HumanId, p.DeviceId, p.IssuedAt, p.ExpiresAt, Convert.ToBase64String(p.Nonce), Convert.ToBase64String(sig));
        using var response = await http.PostAsJsonAsync($"/git/{provider}/repos/{owner}/{repo}/prs/{number}/merge", new GitMergeRequestDto(headSha, title, signOff, approval), ct);
        return ((int)response.StatusCode, await response.Content.ReadAsStringAsync(ct));
    }

    /// <summary>Signs the one-signature grant of a named tool bundle and posts it (doc 45 section 1.15a, doc 32 section 5a). Returns the HTTP status.</summary>
    public async Task<int> GrantBundleAsync(HttpClient http, string bundleId, CancellationToken ct)
    {
        var args = TalentToolGrantApprover.BundleArgsHashFor(bundleId) ?? throw new ArgumentException("Unknown bundle " + bundleId);
        var (p, sig) = Sign(TalentToolGrantApprover.BundleAction, args);
        var dto = new GrantBody(p.Action, p.ApprovalId, Convert.ToHexString(p.ArgsHash).ToLowerInvariant(), p.HumanId, p.DeviceId, p.IssuedAt.ToUnixTimeMilliseconds(), p.ExpiresAt.ToUnixTimeMilliseconds(), Convert.ToHexString(p.Nonce).ToLowerInvariant(), Convert.ToBase64String(sig));
        using var response = await http.PostAsJsonAsync($"/talent/tool-bundles/{bundleId}/grant", dto, ct);
        return (int)response.StatusCode;
    }
}

/// <summary>The owner-signed grant as the server reads it (hex and base64 text); the same shape as the server's route DTO.</summary>
public sealed record GrantBody(string Action, Guid ApprovalId, string ArgsHashHex, Guid HumanId, string DeviceId, long IssuedAtUnixMs, long ExpiresAtUnixMs, string NonceHex, string SignatureBase64);
