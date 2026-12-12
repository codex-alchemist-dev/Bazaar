using System.Text;
using System.Text.Json;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Write;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Setup.FirstRun;
using Bazaar.Server.TalentPool;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.CompanyGrowth.Tests;

/// <summary>The owner's run-time routes (docs/design/45 section 1.15b) against fakes: who may call, what is refused, what is written.</summary>
public sealed class CompanyGrowthRoutesTests
{
    private static readonly Guid _ownerId = Guid.NewGuid();

    private sealed class Auth(string? kind) : IHttpCallerAuthenticator
    {
        public Task<(PrincipalRef? Principal, IResult? Failure)> AuthenticateAsync(HttpContext http) =>
            Task.FromResult<(PrincipalRef?, IResult?)>(kind is null ? (null, Results.StatusCode(401)) : (new PrincipalRef(_ownerId, kind), null));
    }

    private sealed class FakePool : ITalentPool
    {
        public List<SoulManifest> Submitted { get; } = [];
        public bool NeedsGrant { get; set; }
        public bool Reject { get; set; }
        public bool ModelOffWhitelist { get; set; }
        public string? HiredBy { get; private set; }

        public Task<TemplateSubmitResult> SubmitAsync(SoulManifest manifest, string actorId, CancellationToken ct)
        {
            if (Reject) throw new ManifestRejectedException("no");
            Submitted.Add(manifest);
            return Task.FromResult(new TemplateSubmitResult("t-" + manifest.Name.ToLowerInvariant(), 1, "sha", false));
        }

        public Task<string> HireByOwnerAsync(string templateId, int version, string ownerId, CancellationToken ct)
        {
            HiredBy = ownerId;
            if (ModelOffWhitelist) throw new InstantiationRefusedException("model off whitelist", InstantiationRefusal.ModelNotAllowed);
            return NeedsGrant ? throw new InstantiationRefusedException("needs grant", InstantiationRefusal.ToolsNotApproved) : Task.FromResult(Guid.NewGuid().ToString("D"));
        }

        public Task<TalentTemplateView?> GetAsync(string templateId, int? version, CancellationToken ct) => throw new NotSupportedException();
        public Task<IReadOnlyList<TalentTemplateView>> ListAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<TemplateStanding> ProposeHireAsync(string templateId, int version, Guid gcId, string proposerId, DateTimeOffset deadline, CancellationToken ct) => throw new NotSupportedException();
        public Task<string> InstantiateAsync(string templateId, int version, string actorId, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class FakeGcs : IGcProvisioner
    {
        public List<(Guid Id, string Title)> Created { get; } = [];

        public Task<bool> CreateProjectGcAsync(Guid gcId, string title, GcPrincipal owner, CancellationToken ct)
        {
            Created.Add((gcId, title));
            return Task.FromResult(true);
        }

        public Task<bool> CreateAsync(Guid gcId, string typeKey, string title, GcPrincipal owner, IReadOnlyDictionary<string, string>? metadata, CancellationToken ct) => throw new NotSupportedException();
        public Task<Guid?> FindAsync(string typeKey, Guid ownerId, string metadataKey, string metadataValue, CancellationToken ct) => throw new NotSupportedException();
        public Task<bool> AddMemberAsync(Guid gcId, GcPrincipal member, CancellationToken ct) => Task.FromResult(true);
        public Task<Guid> EnsureDmAsync(GcPrincipal first, GcPrincipal second, CancellationToken ct) => throw new NotSupportedException();
    }

    private sealed class Routes : IDefaultAgentRoutes
    {
        public Task<IReadOnlyList<string>> GetWhitelistAsync(IReadOnlyList<string> requestedSources, string profile, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<string>>(["claude:haiku"]);
    }

    private static async Task<(int Status, string Body)> CallAsync(Func<HttpContext, Task<IResult>> handler, string? principalKind, string json, FakePool? pool, FakeGcs? gcs, bool routes = true)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton<IHttpCallerAuthenticator>(new Auth(principalKind));
        if (pool is not null) services.AddSingleton<ITalentPool>(pool);
        if (gcs is not null) services.AddSingleton<IGcProvisioner>(gcs);
        if (routes) services.AddSingleton<IDefaultAgentRoutes>(new Routes());
        var http = new DefaultHttpContext { RequestServices = services.BuildServiceProvider() };
        http.Request.Body = new MemoryStream(Encoding.UTF8.GetBytes(json));
        http.Response.Body = new MemoryStream();
        var result = await handler(http);
        await result.ExecuteAsync(http);
        http.Response.Body.Position = 0;
        return (http.Response.StatusCode, await new StreamReader(http.Response.Body).ReadToEndAsync());
    }

    private const string _agent = """{"name":"Ada","prompt":"You review code."}""";

    [Theory]
    [InlineData("agent")]
    [InlineData("human")]
    public async Task Only_the_owner_may_add_an_agent_or_open_a_chat(string kind)
    {
        var pool = new FakePool();
        var gcs = new FakeGcs();
        Assert.Equal(403, (await CallAsync(CompanyGrowthRoutes.AddAgentAsync, kind, _agent, pool, gcs)).Status);
        Assert.Equal(403, (await CallAsync(CompanyGrowthRoutes.CreateChatAsync, kind, """{"title":"x"}""", pool, gcs)).Status);
        Assert.Empty(pool.Submitted);
        Assert.Empty(gcs.Created);
        Assert.Equal(401, (await CallAsync(CompanyGrowthRoutes.AddAgentAsync, null, _agent, pool, gcs)).Status);
    }

    [Fact]
    public async Task An_owner_hire_takes_the_default_route_models_and_names_the_owner()
    {
        var pool = new FakePool();
        var (status, body) = await CallAsync(CompanyGrowthRoutes.AddAgentAsync, "owner", _agent, pool, null);

        Assert.Equal(201, status);
        using var json = JsonDocument.Parse(body);
        Assert.Equal("hired", json.RootElement.GetProperty("status").GetString());
        Assert.True(Guid.TryParse(json.RootElement.GetProperty("agentId").GetString(), out _));
        Assert.Equal(["claude:haiku"], Assert.Single(pool.Submitted).ModelWhitelist);
        Assert.Equal(_ownerId.ToString("D"), pool.HiredBy);
    }

    [Fact]
    public async Task A_template_that_asks_for_tools_waits_for_the_owner_grant()
    {
        var pool = new FakePool { NeedsGrant = true };
        var (status, body) = await CallAsync(CompanyGrowthRoutes.AddAgentAsync, "owner", """{"name":"Ada","prompt":"p","tools":["kanban.transition"]}""", pool, null);

        Assert.Equal(202, status);
        using var json = JsonDocument.Parse(body);
        Assert.Equal("awaiting_tool_grant", json.RootElement.GetProperty("status").GetString());
        Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("agentId").ValueKind);
    }

    [Fact]
    public async Task A_model_off_the_whitelist_is_a_conflict_even_when_the_template_asks_for_tools()
    {
        var pool = new FakePool { ModelOffWhitelist = true };
        var (status, _) = await CallAsync(CompanyGrowthRoutes.AddAgentAsync, "owner", """{"name":"Ada","prompt":"p","tools":["kanban.transition"]}""", pool, null);

        Assert.Equal(409, status);
    }

    [Fact]
    public async Task A_refused_hire_with_no_tools_is_a_conflict_and_a_bad_manifest_is_a_bad_request()
    {
        Assert.Equal(409, (await CallAsync(CompanyGrowthRoutes.AddAgentAsync, "owner", _agent, new FakePool { NeedsGrant = true }, null)).Status);
        Assert.Equal(400, (await CallAsync(CompanyGrowthRoutes.AddAgentAsync, "owner", _agent, new FakePool { Reject = true }, null)).Status);
        Assert.Equal(400, (await CallAsync(CompanyGrowthRoutes.AddAgentAsync, "owner", """{"name":" ","prompt":"p"}""", new FakePool(), null)).Status);
        Assert.Equal(400, (await CallAsync(CompanyGrowthRoutes.AddAgentAsync, "owner", "not json", new FakePool(), null)).Status);
    }

    [Fact]
    public async Task With_no_model_route_there_is_nothing_to_hire_on()
    {
        Assert.Equal(409, (await CallAsync(CompanyGrowthRoutes.AddAgentAsync, "owner", _agent, new FakePool(), null, routes: false)).Status);
    }

    [Fact]
    public async Task Without_the_modules_the_routes_answer_unavailable()
    {
        Assert.Equal(503, (await CallAsync(CompanyGrowthRoutes.AddAgentAsync, "owner", _agent, null, null)).Status);
        Assert.Equal(503, (await CallAsync(CompanyGrowthRoutes.CreateChatAsync, "owner", """{"title":"x"}""", null, null)).Status);
    }

    [Fact]
    public async Task An_owner_chat_needs_a_title_and_a_dm_needs_exactly_one_agent()
    {
        var gcs = new FakeGcs();
        Assert.Equal(400, (await CallAsync(CompanyGrowthRoutes.CreateChatAsync, "owner", """{"title":" "}""", null, gcs)).Status);
        Assert.Equal(400, (await CallAsync(CompanyGrowthRoutes.CreateChatAsync, "owner", """{"kind":"dm"}""", null, gcs)).Status);
        Assert.Equal(400, (await CallAsync(CompanyGrowthRoutes.CreateChatAsync, "owner", """{"title":"x","kind":"room"}""", null, gcs)).Status);
        Assert.Empty(gcs.Created);

        var (status, body) = await CallAsync(CompanyGrowthRoutes.CreateChatAsync, "owner", """{"title":"  Launch  "}""", null, gcs);
        Assert.Equal(201, status);
        var made = Assert.Single(gcs.Created);
        Assert.Equal("Launch", made.Title);
        using var json = JsonDocument.Parse(body);
        Assert.Equal(made.Id, json.RootElement.GetProperty("gcId").GetGuid());
    }
}
