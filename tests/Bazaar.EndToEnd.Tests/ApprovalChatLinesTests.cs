using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using Bazaar.Approvals;
using Bazaar.Client.Abstractions.Wire;
using Bazaar.Contracts.Approvals;
using Bazaar.Contracts.Wire;
using Bazaar.Contracts.Wire.Codec;
using Bazaar.EndToEnd.Tests.Harness;
using Bazaar.Server.Security.Approvals;
using Npgsql;

namespace Bazaar.EndToEnd.Tests;

/// <summary>
/// Tier 2 approvals are said in the chat (doc 15, "Chat lines, note and revoke" [PROPOSED]; owner rule 2026-12-12: GCs are visual). On the real host, an owner
/// device with a software key signs the decision over the real HTTP routes, and the outcome line is read back from the GC over the wire: approved, denied and
/// revoked each mention the agent that asked. The "approval needed" line needs a Tier 2 tool call, and no tool in the running host is Tier 2 today (GAPS.md), so
/// that line is proven through the real dispatcher on PostgreSQL in <c>ToolDispatcherGrantTests</c> and <c>ApprovalChatDispatchTests</c>.
/// </summary>
public sealed class ApprovalChatLinesTests(EndToEndFixture env) : IClassFixture<EndToEndFixture>
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(60);

    [Fact]
    public async Task The_owner_approving_denying_and_revoking_is_said_in_the_agents_chat_and_mentions_the_agent()
    {
        env.RequireRunning();
        var lane = EndToEndFixture.LaneOf("approval-chat");
        var ct = TestContext.Current.CancellationToken;
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var device = Guid.CreateVersion7();
        await SeedOwnerDeviceAsync(device, key, ct);
        await Sql("INSERT INTO principal_handle (principal_id, principal_kind, handle) VALUES ($1, 'agent', 'appr') ON CONFLICT (principal_id) DO UPDATE SET handle = EXCLUDED.handle", ct, lane.AgentId);

        var approve = await SeedApprovalAsync(lane, "repo.push", ct);
        var deny = await SeedApprovalAsync(lane, "mail.reply", ct);
        var revoke = await SeedApprovalAsync(lane, "repo.merge", ct);

        var client = new WireClient(
            new WebSocketWireTransportFactory(env.Host.WireUri), new JsonWireCodec(), new InMemoryCursorStore(),
            new WireClientOptions { DeviceId = "e2e-approval-chat", DeviceClass = "headless", ClientBuild = "0.0.0-e2e", Credential = EndToEndFixture.DevToken },
            TimeProvider.System);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        cts.CancelAfter(_wait);
        var run = client.RunAsync(cts.Token);
        await client.SubscribeAsync(WireStreams.GcPrefix + lane.GcId.ToString("D"), cts.Token);

        using var http = new HttpClient { BaseAddress = env.Host.HttpBase };
        http.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", EndToEndFixture.DevToken);

        Assert.Equal(204, await PostAsync(http, ApprovalRoutes.Decision(approve.Id), approve, ApprovalDecision.Approve, device, key, ct));
        var approved = await ReadUntilAsync(client, m => m.Text.Contains("the owner approved repo.push", StringComparison.Ordinal), cts.Token);
        Assert.Contains("@appr", approved.Text, StringComparison.Ordinal);
        Assert.Contains(lane.AgentId, approved.Mentions);

        Assert.Equal(204, await PostAsync(http, ApprovalRoutes.Decision(deny.Id), deny, ApprovalDecision.Deny, device, key, ct));
        var denied = await ReadUntilAsync(client, m => m.Text.Contains("the owner denied mail.reply", StringComparison.Ordinal), cts.Token);
        Assert.Contains(lane.AgentId, denied.Mentions);

        Assert.Equal(204, await PostAsync(http, ApprovalRoutes.Decision(revoke.Id), revoke, ApprovalDecision.Approve, device, key, ct));
        await ReadUntilAsync(client, m => m.Text.Contains("the owner approved repo.merge", StringComparison.Ordinal), cts.Token);
        // A revoke must be a Deny, signed as a Deny: an approve decision is a bad request, a Deny signed as an approval is refused, and the grant stays.
        Assert.Equal(400, await PostAsync(http, ApprovalRoutes.Revoke(revoke.Id), revoke, ApprovalDecision.Approve, device, key, ct));
        Assert.Equal(403, await PostAsync(http, ApprovalRoutes.Revoke(revoke.Id), revoke, ApprovalDecision.Deny, device, key, ct, signedAs: ApprovalDecision.Approve));
        Assert.Equal("approved", await ScalarAsync("SELECT status FROM approval WHERE id = $1", revoke.Id, ct));
        Assert.Equal(204, await PostAsync(http, ApprovalRoutes.Revoke(revoke.Id), revoke, ApprovalDecision.Deny, device, key, ct));
        var revoked = await ReadUntilAsync(client, m => m.Text.Contains("the owner revoked repo.merge", StringComparison.Ordinal), cts.Token);
        Assert.Contains(lane.AgentId, revoked.Mentions);
        Assert.Contains("no longer covers", revoked.Text, StringComparison.Ordinal);

        // The status is stored, a second revoke is idempotent and a deny of a used row is a conflict.
        Assert.Equal("revoked", await ScalarAsync("SELECT status FROM approval WHERE id = $1", revoke.Id, ct));
        Assert.Equal(204, await PostAsync(http, ApprovalRoutes.Revoke(revoke.Id), revoke, ApprovalDecision.Deny, device, key, ct));
        Assert.Equal(409, await PostAsync(http, ApprovalRoutes.Revoke(deny.Id), deny, ApprovalDecision.Deny, device, key, ct));

        await cts.CancelAsync();
        try { await run; } catch (OperationCanceledException) { }
    }

    private sealed record Seeded(Guid Id, byte[] Hash, DateTimeOffset ExpiresAt);

    private async Task SeedOwnerDeviceAsync(Guid device, ECDsa key, CancellationToken ct)
    {
        await Sql("INSERT INTO human (id, display_name, role, status) VALUES ($1, 'E2E owner', 'owner', 'active') ON CONFLICT DO NOTHING", ct, EndToEndFixture.OwnerId);
        var human = (Guid)(await ScalarObjectAsync("SELECT id FROM human WHERE role = 'owner' LIMIT 1", ct))!;
        await Sql("INSERT INTO device (id, human_id, label, class) VALUES ($1, $2, 'e2e-software-device', 'other')", ct, device, human);
        await Sql("INSERT INTO approval_key (id, human_id, device_id, public_key) VALUES ($1, $2, $3, $4)", ct, Guid.CreateVersion7(), human, device, key.ExportSubjectPublicKeyInfo());
    }

    private async Task<Seeded> SeedApprovalAsync(EndToEndFixture.Lane lane, string tool, CancellationToken ct)
    {
        var id = Guid.CreateVersion7();
        var hash = RandomNumberGenerator.GetBytes(32);
        var expires = DateTimeOffset.UtcNow.AddHours(2);
        await Sql(
            "INSERT INTO approval (id, agent_id, session_id, tool, target, args_hash, payload, taint_sources, status, requested_at, expires_at, gc_id, note) " +
            "VALUES ($1, $2, $3, $4, NULL, $5, '{}'::jsonb, '[]'::jsonb, 'pending', now(), $6, $7, 'OwnerApprovalRequired')",
            ct, id, lane.AgentId.ToString("D"), Guid.NewGuid(), tool, hash, expires, lane.GcId);
        return new Seeded(id, hash, expires);
    }

    private static async Task<int> PostAsync(HttpClient http, string route, Seeded row, ApprovalDecision decision, Guid device, ECDsa key, CancellationToken ct, ApprovalDecision? signedAs = null)
    {
        var message = ApprovalSignature.Message(row.Id, signedAs ?? decision, row.Hash, row.ExpiresAt, device.ToString("D"));
        var signature = key.SignData(message, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        var kind = decision == ApprovalDecision.Approve ? ApprovalDecisionKind.ApproveOnce : ApprovalDecisionKind.Deny;
        var dto = new ApprovalDecisionDto(row.Id, kind, device.ToString("D"), Convert.ToBase64String(signature), DateTimeOffset.UtcNow);
        using var response = await http.PostAsJsonAsync(route, dto, ct);
        return (int)response.StatusCode;
    }

    private async Task Sql(string sql, CancellationToken ct, params object[] values)
    {
        await using var cmd = env.Db.CreateCommand(sql);
        foreach (var v in values)
        {
            cmd.Parameters.Add(new NpgsqlParameter { Value = v });
        }

        await cmd.ExecuteNonQueryAsync(ct);
    }

    private async Task<object?> ScalarObjectAsync(string sql, CancellationToken ct)
    {
        await using var cmd = env.Db.CreateCommand(sql);
        return await cmd.ExecuteScalarAsync(ct);
    }

    private async Task<string?> ScalarAsync(string sql, Guid id, CancellationToken ct)
    {
        await using var cmd = env.Db.CreateCommand(sql);
        cmd.Parameters.AddWithValue(id);
        return (string?)await cmd.ExecuteScalarAsync(ct);
    }

    private static async Task<WireGcMessage> ReadUntilAsync(WireClient client, Func<WireGcMessage, bool> match, CancellationToken ct)
    {
        while (true)
        {
            var message = await client.Messages.ReadAsync(ct);
            if (match(message))
            {
                return message;
            }
        }
    }
}
