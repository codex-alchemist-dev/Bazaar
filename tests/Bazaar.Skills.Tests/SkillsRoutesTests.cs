using System.Text;
using Bazaar.Server.Wire.Connection;
using Bazaar.Skills.Http;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Skills.Tests;

public sealed class SkillsRoutesTests
{
    private static readonly CancellationToken _ct = CancellationToken.None;

    private static DefaultHttpContext Context(SkillsFixture f, string name, string? digest = null, string? body = null, string? agent = null)
    {
        var services = new ServiceCollection();
        services.AddSingleton(f.Service);
        services.AddSingleton(f.Store);
        services.AddLogging();
        services.AddOptions();
        var http = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        http.Request.RouteValues["name"] = name;
        if (digest is not null)
        {
            http.Request.RouteValues["digest"] = digest;
        }

        if (agent is not null)
        {
            http.Request.RouteValues["agentId"] = agent;
        }

        if (body is not null)
        {
            http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(body));
            http.Request.ContentLength = body.Length;
        }

        return http;
    }

    private static async Task<int> StatusAsync(HttpContext http, IResult result)
    {
        http.Response.Body = new MemoryStream();
        await result.ExecuteAsync(http);
        return http.Response.StatusCode;
    }

    private static readonly PrincipalRef _owner = new(SkillsFixture.Owner, "owner");
    private static readonly PrincipalRef _agent = new(SkillsFixture.Agent, "agent");

    [Fact]
    public async Task Only_the_owner_may_use_any_route()
    {
        using var f = new SkillsFixture();
        f.Write("alpha", "SKILL.md", "# A");
        var http = Context(f, "alpha", new string('a', 64), agent: SkillsFixture.Agent.ToString());

        Assert.Equal(403, await StatusAsync(http, await SkillsRoutes.ListAsync(http, _agent)));
        Assert.Equal(403, await StatusAsync(http, await SkillsRoutes.RegisterAsync(http, _agent)));
        Assert.Equal(403, await StatusAsync(http, await SkillsRoutes.ReviewAsync(http, _agent)));
        Assert.Equal(403, await StatusAsync(http, await SkillsRoutes.RevokeAsync(http, _agent)));
        Assert.Equal(403, await StatusAsync(http, await SkillsRoutes.GrantAsync(http, _agent)));
        Assert.Empty(await f.Store.ListAsync(null, _ct));
        Assert.Empty(await f.Store.ListGrantsAsync(SkillsFixture.Agent, _ct));
    }

    [Fact]
    public async Task The_owner_registers_reviews_and_lists_but_a_review_does_not_approve()
    {
        using var f = new SkillsFixture();
        f.Write("alpha", "SKILL.md", "# A\nbody");

        var register = Context(f, "alpha");
        Assert.Equal(200, await StatusAsync(register, await SkillsRoutes.RegisterAsync(register, _owner)));
        var version = Assert.Single(await f.Store.ListAsync("alpha", _ct));
        Assert.Equal(SkillSourceTrust.External, version.SourceTrust);

        var review = Context(f, "alpha", version.Digest);
        Assert.Equal(204, await StatusAsync(review, await SkillsRoutes.ReviewAsync(review, _owner)));
        Assert.Equal(409, await StatusAsync(review, await SkillsRoutes.ReviewAsync(review, _owner)));
        Assert.Equal(SkillState.Reviewed, (await f.Store.FindAsync("alpha", version.Digest, _ct))!.State);

        var list = Context(f, "alpha");
        Assert.Equal(200, await StatusAsync(list, await SkillsRoutes.ListAsync(list, _owner)));
    }

    [Fact]
    public async Task Approve_without_a_valid_signed_body_approves_nothing()
    {
        using var f = new SkillsFixture();
        f.Write("alpha", "SKILL.md", "# A");
        var digest = (await f.Service.RegisterAsync("alpha", SkillSourceTrust.Owner, "o", _ct)).Digest!;
        await f.Service.ReviewAsync("alpha", digest, "o", _ct);

        var empty = Context(f, "alpha", digest);
        Assert.Equal(400, await StatusAsync(empty, await SkillsRoutes.ApproveAsync(empty, _owner)));

        var badSignature = ApprovalBody(digest, signature: [9], human: SkillsFixture.Owner);
        var refused = Context(f, "alpha", digest, badSignature);
        Assert.Equal(403, await StatusAsync(refused, await SkillsRoutes.ApproveAsync(refused, _owner)));

        var someoneElse = ApprovalBody(digest, signature: FakeVerifier.Good, human: Guid.NewGuid());
        var other = Context(f, "alpha", digest, someoneElse);
        Assert.Equal(403, await StatusAsync(other, await SkillsRoutes.ApproveAsync(other, _owner)));
        Assert.Equal(SkillState.Reviewed, (await f.Store.FindAsync("alpha", digest, _ct))!.State);

        var good = Context(f, "alpha", digest, ApprovalBody(digest, FakeVerifier.Good, SkillsFixture.Owner));
        Assert.Equal(204, await StatusAsync(good, await SkillsRoutes.ApproveAsync(good, _owner)));
        Assert.Equal(SkillState.Approved, (await f.Store.FindAsync("alpha", digest, _ct))!.State);
    }

    [Fact]
    public async Task The_owner_grants_and_removes_a_grant()
    {
        using var f = new SkillsFixture();
        var grant = Context(f, "alpha", agent: SkillsFixture.Agent.ToString());

        Assert.Equal(204, await StatusAsync(grant, await SkillsRoutes.GrantAsync(grant, _owner)));
        Assert.Equal(["alpha"], await f.Store.ListGrantsAsync(SkillsFixture.Agent, _ct));
        Assert.Equal(204, await StatusAsync(grant, await SkillsRoutes.UngrantAsync(grant, _owner)));
        Assert.Empty(await f.Store.ListGrantsAsync(SkillsFixture.Agent, _ct));
        var bad = Context(f, "alpha", agent: "not-a-guid");
        Assert.Equal(400, await StatusAsync(bad, await SkillsRoutes.GrantAsync(bad, _owner)));
    }

    private static string ApprovalBody(string digest, byte[] signature, Guid human) =>
        System.Text.Json.JsonSerializer.Serialize(new
        {
            action = SkillService.ApproveAction,
            approvalId = Guid.NewGuid(),
            argsHashHex = Convert.ToHexString(SkillService.ArgsHashFor("alpha", digest)),
            humanId = human,
            deviceId = "dev-1",
            issuedAtUnixMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds(),
            expiresAtUnixMs = DateTimeOffset.UtcNow.AddMinutes(5).ToUnixTimeMilliseconds(),
            nonceHex = new string('0', 32),
            signatureBase64 = Convert.ToBase64String(signature),
        });

    private static async Task<(int Status, string Body)> ReadAsync(HttpContext http, IResult result)
    {
        var body = new MemoryStream();
        http.Response.Body = body;
        await result.ExecuteAsync(http);
        return (http.Response.StatusCode, Encoding.UTF8.GetString(body.ToArray()));
    }

    [Fact]
    public async Task The_read_routes_are_owner_only()
    {
        using var f = new SkillsFixture();
        f.Write("alpha", "SKILL.md", "# A");
        var http = Context(f, "alpha", new string('a', 64), agent: SkillsFixture.Agent.ToString());

        Assert.Equal(403, await StatusAsync(http, await SkillsRoutes.FoldersAsync(http, _agent)));
        Assert.Equal(403, await StatusAsync(http, await SkillsRoutes.FilesAsync(http, _agent)));
        Assert.Equal(403, await StatusAsync(http, await SkillsRoutes.AgentGrantsAsync(http, _agent)));
    }

    [Fact]
    public async Task The_owner_reads_folders_and_the_files_of_a_version_only_while_they_hash_to_its_digest()
    {
        using var f = new SkillsFixture();
        f.Write("alpha", "SKILL.md", "# A\nbody");
        f.Write("beta", "SKILL.md", "# B");
        var folders = Context(f, "alpha");
        var (status, body) = await ReadAsync(folders, await SkillsRoutes.FoldersAsync(folders, _owner));
        Assert.Equal(200, status);
        Assert.Equal("[\"alpha\",\"beta\"]", body);

        var register = Context(f, "alpha");
        Assert.Equal(200, await StatusAsync(register, await SkillsRoutes.RegisterAsync(register, _owner)));
        var version = Assert.Single(await f.Store.ListAsync("alpha", _ct));

        var files = Context(f, "alpha", version.Digest);
        (status, body) = await ReadAsync(files, await SkillsRoutes.FilesAsync(files, _owner));
        Assert.Equal(200, status);
        Assert.Contains("\"path\":\"SKILL.md\"", body, StringComparison.Ordinal);
        Assert.Contains("\"text\":\"# A\\nbody\"", body, StringComparison.Ordinal);
        Assert.Contains(version.Digest, body, StringComparison.Ordinal);

        // A file edited after registration: the version's text is no longer what the Vault holds, so nothing is served.
        f.Write("alpha", "SKILL.md", "# A\nchanged");
        var changed = Context(f, "alpha", version.Digest);
        (status, body) = await ReadAsync(changed, await SkillsRoutes.FilesAsync(changed, _owner));
        Assert.Equal(409, status);
        Assert.DoesNotContain("changed", body.Replace("text_changed", "", StringComparison.Ordinal), StringComparison.Ordinal);

        var unknown = Context(f, "alpha", new string('b', 64));
        Assert.Equal(404, await StatusAsync(unknown, await SkillsRoutes.FilesAsync(unknown, _owner)));
        var bad = Context(f, "Bad Name", version.Digest);
        Assert.Equal(400, await StatusAsync(bad, await SkillsRoutes.FilesAsync(bad, _owner)));
    }

    [Fact]
    public async Task The_owner_reads_the_grants_of_one_agent()
    {
        using var f = new SkillsFixture();
        var agent = SkillsFixture.Agent.ToString();
        var empty = Context(f, "alpha", agent: agent);
        var (status, body) = await ReadAsync(empty, await SkillsRoutes.AgentGrantsAsync(empty, _owner));
        Assert.Equal(200, status);
        Assert.Equal("[]", body);

        var grant = Context(f, "alpha", agent: agent);
        Assert.Equal(204, await StatusAsync(grant, await SkillsRoutes.GrantAsync(grant, _owner)));
        var after = Context(f, "alpha", agent: agent);
        (status, body) = await ReadAsync(after, await SkillsRoutes.AgentGrantsAsync(after, _owner));
        Assert.Equal(200, status);
        Assert.Equal("[\"alpha\"]", body);

        var bad = Context(f, "alpha", agent: "not-a-guid");
        Assert.Equal(400, await StatusAsync(bad, await SkillsRoutes.AgentGrantsAsync(bad, _owner)));
    }
}
