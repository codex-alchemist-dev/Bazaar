using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Server.TalentPool.Http.Tests;

/// <summary>Without the Talent Pool module the routes answer 503 instead of crashing the request (docs/design/BAZAAR-COMPONENTS.md section 4.3).</summary>
public sealed class TalentPoolMissingTests : IAsyncLifetime
{
    private WebApplication _app = null!;
    private HttpClient _http = null!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        _app = builder.Build();
        _app.MapBazaarTalentLibrary(route => route);
        _app.MapBazaarTalentToolGrants(route => route);
        await _app.StartAsync();
        _http = new HttpClient { BaseAddress = new Uri(_app.Urls.First()) };
    }

    public async ValueTask DisposeAsync()
    {
        _http.Dispose();
        await _app.DisposeAsync();
    }

    [Theory]
    [InlineData("/talent/templates")]
    [InlineData("/talent/templates/t1/versions")]
    [InlineData("/talent/templates/t1/diff")]
    [InlineData("/talent/tool-grants/pending")]
    public async Task Get_routes_answer_503(string path)
    {
        using var response = await _http.GetAsync(path, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
    }

    [Fact]
    public async Task The_grant_route_answers_503_unavailable()
    {
        using var content = new StringContent("{}", Encoding.UTF8, "application/json");
        using var response = await _http.PostAsync("/talent/templates/t1/versions/1/tool-grant", content, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Contains("unavailable", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }
}
