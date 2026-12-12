using System.Text.Json;
using Bazaar.Approvals;
using Bazaar.Contracts.Gateway;
using Bazaar.Server.Agents.Turns;
using Bazaar.Server.Agents.Turns.Context;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Host.Startup;
using Bazaar.Skills;
using Bazaar.Testing.Postgres;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// The Skills module in the real host composition (docs/design/99-skills-module.md, PROPOSED): every embedded migration runs, then an agent with an
/// owner-approved grant sees the skill index in its context, calls <c>skills.load</c> through the host's own tool dispatcher (policy and hook chain
/// included) and the load is audited with the digest in Postgres. An agent without a grant sees and loads nothing. The owner's signature check is
/// replaced by an accept-one-byte verifier, because a signing device is not part of this host test; the real gate is covered in Bazaar.Skills.Tests.
/// </summary>
public sealed class SkillsHostTests
{
    private const string _dbEnv = "BAZAAR_HOST_SKILLS_TEST_DB";
    private const string _tokenEnv = "BAZAAR_HOST_SKILLS_TEST_TOKEN";
    private static readonly Guid _granted = Guid.Parse("00000000-0000-0000-0000-0000000005a1");
    private static readonly Guid _stranger = Guid.Parse("00000000-0000-0000-0000-0000000005a2");
    private static readonly Guid _owner = Guid.Parse("00000000-0000-0000-0000-0000000005a0");

    private sealed class AcceptOneByte : IOwnerSignatureVerifier
    {
        public Task<OwnerSignatureVerdict> VerifyAsync(OwnerPayload payload, byte[] signature, DateTimeOffset now, CancellationToken cancellationToken) =>
            Task.FromResult(signature.Length == 1 && signature[0] == 1 ? OwnerSignatureVerdict.Valid : OwnerSignatureVerdict.BadSignature);
    }

    [Fact]
    public async Task A_granted_agent_sees_the_index_loads_the_skill_through_the_dispatcher_and_the_digest_is_logged()
    {
        Assert.SkipWhen(PgSource.IsUnsupportedHost, "No test PostgreSQL available.");
        var ct = TestContext.Current.CancellationToken;
        await using var db = await PgTestDatabase.CreateAsync("hostskills", (_, _) => Task.CompletedTask, ct);
        var dataRoot = Path.Combine(Path.GetTempPath(), "bazaar-host-skills-" + Guid.NewGuid().ToString("N"));
        var vaultPath = Path.Combine(dataRoot, "vault");
        Directory.CreateDirectory(Path.Combine(vaultPath, "skills", "retry-policy"));
        await File.WriteAllTextAsync(Path.Combine(vaultPath, "skills", "retry-policy", "SKILL.md"), "---\ndescription: How to retry flaky calls.\n---\n# Retry\nWait longer each time.\n", ct);
        await File.WriteAllTextAsync(Path.Combine(vaultPath, "skills", "retry-policy", "run.sh"), "#!/bin/sh\nexit 1\n", ct);
        Environment.SetEnvironmentVariable(_dbEnv, db.ConnectionString);
        Environment.SetEnvironmentVariable(_tokenEnv, "dev-secret-for-skills-host-test");
        try
        {
            var configuration = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Bazaar:Host:DataVolume:DevOptOut"] = "true",
                ["Bazaar:Host:DataRoot"] = dataRoot,
                ["Bazaar:Host:DatabaseConnectionReference"] = "env:" + _dbEnv,
                ["Bazaar:DevAuth:Enabled"] = "true",
                ["Bazaar:DevAuth:TokenSecret"] = "env:" + _tokenEnv,
                ["Skills:VaultRepoPath"] = vaultPath,
            }).Build();
            var output = new StringWriter();
            Assert.True(0 == await MigrateSubcommand.RunAsync([], output, configuration, ct), output.ToString());

            var builder = Microsoft.Extensions.Hosting.Host.CreateApplicationBuilder();
            builder.Configuration.AddConfiguration(configuration);
            builder.Services.AddBazaarHostApplication(builder.Configuration);
            builder.Services.AddSingleton<IOwnerSignatureVerifier, AcceptOneByte>();
            using var host = builder.Build();
            var sp = host.Services;

            // The owner's side: register the Vault folder, review it, approve it with a signature over its digest, grant it to one agent.
            var service = sp.GetRequiredService<SkillService>();
            var digest = (await service.RegisterAsync("retry-policy", SkillSourceTrust.External, _owner.ToString("D"), ct)).Digest!;
            Assert.Equal(SkillActionOutcome.Done, await service.ReviewAsync("retry-policy", digest, _owner.ToString("D"), ct));
            var payload = new OwnerPayload(SkillService.ApproveAction, Guid.NewGuid(), SkillService.ArgsHashFor("retry-policy", digest), null, _owner, "dev-1",
                DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddMinutes(5), new byte[OwnerSignedPayload.NonceLength]);
            Assert.Equal(SkillActionOutcome.Done, await service.ApproveAsync("retry-policy", digest, payload, [1], ct));
            await service.GrantAsync(_granted, "retry-policy", _owner.ToString("D"), ct);

            // The index reaches the host's context sources for the granted agent, and only for it.
            var sources = sp.GetServices<IContextSource>().OfType<SkillsContextSource>().Single();
            var request = (Guid agent) => new TurnContextRequest(agent, Guid.NewGuid(), Bazaar.Server.Agents.TurnRole.Actor, "test", []);
            var index = Assert.Single(await sources.ReadAsync(request(_granted), ct));
            Assert.Contains("retry-policy: How to retry flaky calls.", index.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("Wait longer", index.Text, StringComparison.Ordinal);
            Assert.Empty(await sources.ReadAsync(request(_stranger), ct));

            // The load goes through the host's dispatcher: policy, hook chain, then the tool.
            var dispatcher = sp.GetRequiredService<IToolDispatcher>();
            ToolDispatchRequest Call(Guid agent) => new(agent, Guid.NewGuid(), Guid.NewGuid(), Bazaar.Server.Agents.TurnRole.Actor,
                new ModelToolCall("c1", SkillsLoadTool.ToolName, """{"name":"retry-policy"}"""), Idempotent: false);
            var loaded = await dispatcher.InvokeAsync(Call(_granted), ct);
            Assert.Equal(ToolDispatchOutcome.Executed, loaded.Outcome);
            using (var reply = JsonDocument.Parse(loaded.ResultJson!))
            {
                Assert.True(reply.RootElement.GetProperty("ok").GetBoolean(), loaded.ResultJson);
                Assert.Equal(digest, reply.RootElement.GetProperty("digest").GetString());
                Assert.Equal("hard", reply.RootElement.GetProperty("taint").GetString());
                Assert.Contains("Wait longer each time.", reply.RootElement.GetProperty("text").GetString(), StringComparison.Ordinal);
                Assert.DoesNotContain("exit 1", reply.RootElement.GetProperty("text").GetString(), StringComparison.Ordinal);
            }

            // The agent without a grant is refused by the tool, not by luck.
            var refused = await dispatcher.InvokeAsync(Call(_stranger), ct);
            Assert.Equal(ToolDispatchOutcome.Executed, refused.Outcome);
            using (var reply = JsonDocument.Parse(refused.ResultJson!))
            {
                Assert.False(reply.RootElement.GetProperty("ok").GetBoolean());
            }

            // Postgres holds the audit trail: the approval and the load, each naming the digest.
            var audit = await sp.GetRequiredService<ISkillStore>().ListAuditAsync("retry-policy", ct);
            Assert.Contains(audit, a => a.Action == SkillAuditActions.Approve && a.Digest == digest);
            Assert.Contains(audit, a => a.Action == SkillAuditActions.Load && a.Digest == digest && a.Actor.Contains(_granted.ToString("D"), StringComparison.Ordinal));
            await using var cmd = db.DataSource.CreateCommand("SELECT count(*) FROM skill_audit WHERE action = 'load' AND digest = $1");
            cmd.Parameters.AddWithValue(digest);
            Assert.Equal(1L, (long)(await cmd.ExecuteScalarAsync(ct))!);
        }
        finally
        {
            Environment.SetEnvironmentVariable(_dbEnv, null);
            Environment.SetEnvironmentVariable(_tokenEnv, null);
            try { Directory.Delete(dataRoot, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
        }
    }
}
