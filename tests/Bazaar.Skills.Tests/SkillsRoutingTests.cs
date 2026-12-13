using System.Net;
using System.Text;
using Bazaar.Server.Wire.Connection;
using Bazaar.Skills.Http;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Skills.Tests;

/// <summary>The route table as a real router sees it: every Skills route answers its own method (no 405 from a template that shadows another).</summary>
public sealed class SkillsRoutingTests
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    [Fact]
    public async Task Every_route_is_reached_with_its_own_method()
    {
        using var f = new SkillsFixture();
        f.Write("alpha", "SKILL.md", "# A\nbody");
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(f.Service);
        builder.Services.AddSingleton(f.Store);
        await using var app = builder.Build();
        var owner = new PrincipalRef(SkillsFixture.Owner, "owner");
        app.MapBazaarSkills((http, run) => run(http, owner));
        await app.StartAsync(_ct);
        using var client = app.GetTestClient();

        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/skills/folders", _ct)).StatusCode);
        // A JSON body sent chunked, with no Content-Length, as System.Net.Http.Json sends it: the source trust must still be read.
        using var chunked = new StringContent("{\"source\":\"owner\"}", Encoding.UTF8, "application/json");
        chunked.Headers.ContentLength = null;
        using var request = new HttpRequestMessage(HttpMethod.Post, "/skills/alpha/register") { Content = chunked };
        request.Headers.TransferEncodingChunked = true;
        using var register = await client.SendAsync(request, _ct);
        Assert.Equal(HttpStatusCode.OK, register.StatusCode);
        var version = Assert.Single(await f.Store.ListAsync("alpha", _ct));
        Assert.Equal(SkillSourceTrust.Owner, version.SourceTrust);
        var digest = version.Digest;
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/skills/alpha/versions/{digest}/files", _ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/skills/alpha/versions/{digest}/review", null, _ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PutAsync($"/skills/alpha/grants/{SkillsFixture.Agent}", null, _ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync($"/skills/agents/{SkillsFixture.Agent}/grants", _ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.DeleteAsync($"/skills/alpha/grants/{SkillsFixture.Agent}", _ct)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await client.PostAsync($"/skills/alpha/versions/{digest}/revoke", null, _ct)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/skills", _ct)).StatusCode);
    }
}
