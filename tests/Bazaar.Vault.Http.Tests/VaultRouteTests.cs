using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Bazaar.Server.Vault.Search;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Bazaar.Vault.Http.Tests;

/// <summary>The Vault's HTTP routes over a recording fake of the Vault search service, behind a stand-in for the host guard.</summary>
public sealed class VaultRouteTests
{
    private static readonly Guid _owner = Guid.Parse("00000000-0000-7000-8000-0000000000a0");
    private static readonly Guid _alice = Guid.Parse("00000000-0000-7000-8000-0000000000a1");
    private static readonly Guid _human = Guid.Parse("00000000-0000-7000-8000-0000000000b2");
    private static readonly Guid _vault = Guid.Parse("00000000-0000-7000-8000-00000000d001");
    private static readonly Guid _doc = Guid.Parse("00000000-0000-7000-8000-00000000e001");
    private const string _vaultParam = "vault=00000000-0000-7000-8000-00000000d001";
    private const string _docParam = "doc=00000000-0000-7000-8000-00000000e001";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    /// <summary>Records what the routes asked for and answers with what the test set.</summary>
    private sealed class RecordingVaultSearch : IVaultSearchService
    {
        public List<VaultSearchQuery> Queries { get; } = [];
        public List<VaultCaller> Fetched { get; } = [];
        public VaultSearchResult Result { get; set; } = new([], LexicalOnly: true, IndexedCommit: null);
        public string? Body { get; set; }

        public Task<VaultSearchResult> SearchAsync(VaultSearchQuery query, CancellationToken cancellationToken)
        {
            Queries.Add(query);
            return Task.FromResult(Result);
        }

        public Task<string?> FetchBodyAsync(Guid vaultId, Guid docId, int ordinal, VaultCaller caller, CancellationToken cancellationToken)
        {
            Fetched.Add(caller);
            return Task.FromResult(Body);
        }
    }

    private sealed class AgentCallers : IVaultCallerFactory
    {
        public VaultCaller ForAgent(Guid agentId) => new(IsOwner: false, AgentOwner: "agent:" + agentId.ToString("D"));
    }

    /// <summary>Stands in for <c>HttpCallerGuard.Guarded</c>: bearer token to principal, 401 otherwise.</summary>
    private static Task<IResult> GuardAsync(HttpContext http, Func<HttpContext, PrincipalRef, Task<IResult>> run)
    {
        var header = http.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
        var principal = token switch
        {
            "owner" => new PrincipalRef(_owner, "owner"),
            "alice" => new PrincipalRef(_alice, "agent"),
            "human" => new PrincipalRef(_human, "human"),
            _ => null,
        };
        return principal is null ? Task.FromResult(Results.StatusCode(StatusCodes.Status401Unauthorized)) : run(http, principal);
    }

    private static async Task<(WebApplication App, HttpClient Client, RecordingVaultSearch Search)> StartAsync(
        bool withSearch = true, bool withCallers = true, string? searchMaxResults = null, Guid? configuredVault = null)
    {
        var values = new Dictionary<string, string?>();
        if (searchMaxResults is not null) values["Bazaar:Http:SearchMaxResults"] = searchMaxResults;
        if (configuredVault is { } configured) values["Memory:Vault:VaultId"] = configured.ToString("D");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Configuration.AddInMemoryCollection(values);
        builder.Services.AddRouting();
        builder.Services.AddBazaarVaultHttp(builder.Configuration);
        var search = new RecordingVaultSearch();
        if (withSearch) builder.Services.AddSingleton<IVaultSearchService>(search);
        if (withCallers) builder.Services.AddSingleton<IVaultCallerFactory>(new AgentCallers());
        var app = builder.Build();
        app.MapBazaarVaultRoutes(GuardAsync);
        await app.StartAsync(Ct);
        return (app, app.GetTestClient(), search);
    }

    private static HttpRequestMessage Req(string url, string? token = "alice")
    {
        var request = new HttpRequestMessage(HttpMethod.Get, url);
        if (token is not null) request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        return request;
    }

    private static async Task<JsonElement> JsonAsync(HttpResponseMessage response)
    {
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(Ct));
        return doc.RootElement.Clone();
    }

    private static VaultCard Card(string title = "Auth notes") => new(
        _doc,
        Ordinal: 2,
        Path: "company/auth.md",
        Title: title,
        Type: "note",
        Project: "bazaar",
        HeadingPath: ["Auth", "Tokens"],
        Basis: VaultHitBasis.Extracted,
        Score: 0.5,
        Gist: "How tokens rotate",
        ApproxTokens: 42);

    [Theory]
    [InlineData("/vault/search?" + _vaultParam + "&q=x")]
    [InlineData("/vault/doc?" + _vaultParam + "&" + _docParam + "&ordinal=0")]
    public async Task Unauthenticated_requests_are_rejected(string url)
    {
        var (app, client, _) = await StartAsync();
        await using (app)
        {
            var none = await client.SendAsync(Req(url, token: null), Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);
            var bad = await client.SendAsync(Req(url, token: "wrong"), Ct);
            Assert.Equal(HttpStatusCode.Unauthorized, bad.StatusCode);
        }
    }

    [Fact]
    public async Task Vault_search_rejects_bad_parameters_before_searching()
    {
        var (app, client, search) = await StartAsync();
        await using (app)
        {
            var noVault = await client.SendAsync(Req("/vault/search?q=auth"), Ct);
            Assert.Equal(HttpStatusCode.BadRequest, noVault.StatusCode);
            var emptyQuery = await client.SendAsync(Req("/vault/search?" + _vaultParam + "&q="), Ct);
            Assert.Equal(HttpStatusCode.BadRequest, emptyQuery.StatusCode);
            var longQuery = await client.SendAsync(Req("/vault/search?" + _vaultParam + "&q=" + new string('x', 201)), Ct);
            Assert.Equal(HttpStatusCode.BadRequest, longQuery.StatusCode);
            var longProject = await client.SendAsync(Req("/vault/search?" + _vaultParam + "&q=x&project=" + new string('p', 201)), Ct);
            Assert.Equal(HttpStatusCode.BadRequest, longProject.StatusCode);
            Assert.Empty(search.Queries);
        }
    }

    [Fact]
    public async Task A_search_that_names_no_vault_or_the_empty_one_uses_the_instances_own_vault()
    {
        var (app, client, search) = await StartAsync(configuredVault: _vault);
        await using (app)
        {
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Req("/vault/search?q=owner", "owner"), Ct)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(Req("/vault/search?vault=00000000-0000-0000-0000-000000000000&q=owner", "owner"), Ct)).StatusCode);
            Assert.All(search.Queries, q => Assert.Equal(_vault, q.VaultId));
            Assert.Equal(2, search.Queries.Count);
            Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(Req("/vault/search?vault=nope&q=owner", "owner"), Ct)).StatusCode);
        }
    }

    [Fact]
    public async Task A_nul_in_a_search_query_or_filter_is_a_400()
    {
        var (app, client, search) = await StartAsync();
        await using (app)
        {
            var query = await client.SendAsync(Req("/vault/search?" + _vaultParam + "&q=au%00th"), Ct);
            Assert.Equal(HttpStatusCode.BadRequest, query.StatusCode);
            var project = await client.SendAsync(Req("/vault/search?" + _vaultParam + "&q=x&project=p%00"), Ct);
            Assert.Equal(HttpStatusCode.BadRequest, project.StatusCode);
            var type = await client.SendAsync(Req("/vault/search?" + _vaultParam + "&q=x&type=t%00"), Ct);
            Assert.Equal(HttpStatusCode.BadRequest, type.StatusCode);
            Assert.Empty(search.Queries);
        }
    }

    [Fact]
    public async Task Vault_doc_rejects_missing_or_malformed_parameters()
    {
        var (app, client, search) = await StartAsync();
        await using (app)
        {
            var missing = await client.SendAsync(Req("/vault/doc?" + _vaultParam + "&" + _docParam), Ct);
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);
            var notAGuid = await client.SendAsync(Req("/vault/doc?vault=nope&" + _docParam + "&ordinal=0"), Ct);
            Assert.Equal(HttpStatusCode.BadRequest, notAGuid.StatusCode);
            Assert.Empty(search.Fetched);
        }
    }

    [Fact]
    public async Task Vault_doc_is_unavailable_when_the_search_component_is_not_registered()
    {
        var (app, client, _) = await StartAsync(withSearch: false);
        await using (app)
        {
            var response = await client.SendAsync(Req("/vault/doc?" + _vaultParam + "&" + _docParam + "&ordinal=0"), Ct);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }
    }

    [Fact]
    public async Task Vault_search_is_unavailable_when_the_search_component_is_not_registered()
    {
        var (app, client, _) = await StartAsync(withSearch: false);
        await using (app)
        {
            var response = await client.SendAsync(Req("/vault/search?" + _vaultParam + "&q=auth"), Ct);
            Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        }
    }

    [Fact]
    public async Task Vault_search_returns_the_cards_the_search_service_gave()
    {
        var (app, client, search) = await StartAsync();
        await using (app)
        {
            search.Result = new VaultSearchResult([Card()], LexicalOnly: false, IndexedCommit: "abc123");

            var response = await client.SendAsync(Req("/vault/search?" + _vaultParam + "&q=auth&project=bazaar&type=note&limit=3"), Ct);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = await JsonAsync(response);
            Assert.False(json.GetProperty("lexical_only").GetBoolean());
            Assert.Equal("abc123", json.GetProperty("indexed_commit").GetString());
            var card = json.GetProperty("cards")[0];
            Assert.Equal(_doc, card.GetProperty("doc_id").GetGuid());
            Assert.Equal(2, card.GetProperty("ordinal").GetInt32());
            Assert.Equal("company/auth.md", card.GetProperty("path").GetString());
            Assert.Equal("Extracted", card.GetProperty("basis").GetString());
            Assert.Equal(42, card.GetProperty("approx_tokens").GetInt32());
            Assert.Equal(["Auth", "Tokens"], card.GetProperty("heading_path").EnumerateArray().Select(e => e.GetString()));

            var query = Assert.Single(search.Queries);
            Assert.Equal(_vault, query.VaultId);
            Assert.Equal("auth", query.Text);
            Assert.Equal("bazaar", query.Project);
            Assert.Equal("note", query.Type);
            Assert.Equal(3, query.Limit);
        }
    }

    [Fact]
    public async Task Owner_searches_as_the_owner_and_an_agent_as_its_own_caller()
    {
        var (app, client, search) = await StartAsync();
        await using (app)
        {
            await client.SendAsync(Req("/vault/search?" + _vaultParam + "&q=auth", "owner"), Ct);
            await client.SendAsync(Req("/vault/search?" + _vaultParam + "&q=auth", "alice"), Ct);
            await client.SendAsync(Req("/vault/search?" + _vaultParam + "&q=auth", "human"), Ct);

            Assert.Equal(3, search.Queries.Count);
            Assert.Equal(VaultCaller.Owner, search.Queries[0].Caller);
            Assert.Equal(new VaultCaller(IsOwner: false, AgentOwner: "agent:" + _alice.ToString("D")), search.Queries[1].Caller);
            Assert.Equal(new VaultCaller(IsOwner: false, AgentOwner: null), search.Queries[2].Caller);
        }
    }

    [Fact]
    public async Task Search_limit_defaults_to_ten_and_is_clamped_to_the_configured_maximum()
    {
        var (app, client, search) = await StartAsync(searchMaxResults: "3");
        await using (app)
        {
            await client.SendAsync(Req("/vault/search?" + _vaultParam + "&q=auth"), Ct);
            await client.SendAsync(Req("/vault/search?" + _vaultParam + "&q=auth&limit=500"), Ct);
            await client.SendAsync(Req("/vault/search?" + _vaultParam + "&q=auth&limit=0"), Ct);

            Assert.Equal([3, 3, 1], search.Queries.Select(q => q.Limit));
        }
    }

    [Fact]
    public async Task Search_limit_default_is_ten_when_the_maximum_allows_it()
    {
        var (app, client, search) = await StartAsync();
        await using (app)
        {
            await client.SendAsync(Req("/vault/search?" + _vaultParam + "&q=auth"), Ct);

            Assert.Equal(10, Assert.Single(search.Queries).Limit);
        }
    }

    [Fact]
    public async Task Vault_doc_returns_the_body_for_a_readable_block()
    {
        var (app, client, search) = await StartAsync();
        await using (app)
        {
            search.Body = "## Tokens\nThey rotate hourly.";

            var response = await client.SendAsync(Req("/vault/doc?" + _vaultParam + "&" + _docParam + "&ordinal=2", "owner"), Ct);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("## Tokens\nThey rotate hourly.", (await JsonAsync(response)).GetProperty("body").GetString());
            Assert.Equal(VaultCaller.Owner, Assert.Single(search.Fetched));
        }
    }

    [Fact]
    public async Task Vault_doc_answers_404_when_the_block_is_absent_or_unreadable()
    {
        var (app, client, search) = await StartAsync();
        await using (app)
        {
            search.Body = null;

            var response = await client.SendAsync(Req("/vault/doc?" + _vaultParam + "&" + _docParam + "&ordinal=0"), Ct);

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("not_found", (await JsonAsync(response)).GetProperty("error").GetString());
        }
    }

    [Fact]
    public async Task Vault_search_reads_the_limit_from_the_bazaar_http_section()
    {
        var values = new Dictionary<string, string?> { ["Bazaar:Http:SearchMaxResults"] = "7" };
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(values).Build();
        var services = new ServiceCollection();

        services.AddBazaarVaultHttp(configuration);

        using var provider = services.BuildServiceProvider();
        Assert.Equal(7, provider.GetRequiredService<VaultHttpOptions>().SearchMaxResults);
        Assert.Equal(7, provider.GetRequiredService<IOptions<VaultHttpOptions>>().Value.SearchMaxResults);
    }

    [Fact]
    public void Search_max_results_default_is_fifty_and_zero_is_rejected()
    {
        var validator = new VaultHttpOptionsValidator();

        Assert.Equal(50, new VaultHttpOptions().SearchMaxResults);
        Assert.True(validator.Validate(null, new VaultHttpOptions()).Succeeded);
        Assert.True(validator.Validate(null, new VaultHttpOptions { SearchMaxResults = 0 }).Failed);
        Assert.True(validator.Validate(null, new VaultHttpOptions { SearchMaxResults = -1 }).Failed);
    }
}
