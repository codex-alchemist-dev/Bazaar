using System.Net;
using System.Net.Http.Headers;
using Bazaar.Contracts.Git;
using Bazaar.Http.RateLimiting;
using Bazaar.Server.Git;
using Bazaar.Server.Git.Merge;
using Bazaar.Server.Git.Reads;
using Bazaar.Server.Host.Composition;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Remote;
using Bazaar.Server.Wire.Connection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Bazaar.Server.Host.Tests;

/// <summary>
/// The host maps the neutral git routes (doc 52, Wire and routes) on the guarded HTTP surface. Without a bearer every route answers
/// 401, so the routes exist and are guarded; with a valid bearer the read route answers 200 from the repo directory.
/// </summary>
public sealed class GitRoutesHostTests : IAsyncLifetime
{
    private const string _goodToken = "good-token";
    private WebApplication _app = null!;
    private HttpClient _client = null!;

    public async ValueTask InitializeAsync()
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(Options.Create(new WireOptions()));
        builder.Services.AddSingleton<IConnectionAuthenticator>(new TokenAuthenticator());
        builder.Services.AddSingleton<IHttpRateLimiter>(new AllowEverything());
        builder.Services.AddSingleton<IGitRepositoryDirectory>(new EmptyDirectory());
        builder.Services.AddSingleton<IOwnerSignedMergeGate>(new RefusingMergeGate());
        builder.Services.AddSingleton<IGitReadService>(new UnusedReadService());
        builder.Services.AddSingleton<Bazaar.Server.Http.Auth.IHttpCallerAuthenticator, Bazaar.Server.Http.Auth.HttpCallerAuthenticator>();
        builder.Services.AddSingleton(TimeProvider.System);

        _app = builder.Build();
        _app.MapBazaarGitReads(route => route.RequireBazaarAuth());
        _app.MapBazaarGitMerge(route => route.RequireBazaarAuth());
        await _app.StartAsync(TestContext.Current.CancellationToken);
        _client = _app.GetTestClient();
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _app.DisposeAsync();
    }

    [Fact]
    public async Task Read_route_without_a_bearer_is_refused_with_401()
    {
        using var response = await _client.GetAsync("/git/repos", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Read_route_with_a_valid_bearer_answers_200()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/git/repos");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _goodToken);

        using var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("[]", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Merge_route_is_mapped_and_guarded()
    {
        using var response = await _client.PostAsync("/git/github/repos/owner/repo/prs/1/merge", new StringContent("{}"), TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Merge_route_with_a_bearer_but_no_body_answers_400_not_404()
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/git/github/repos/owner/repo/prs/1/merge");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", _goodToken);
        request.Content = new StringContent(string.Empty);

        using var response = await _client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    private sealed class TokenAuthenticator : IConnectionAuthenticator
    {
        public ValueTask<AuthResult> AuthenticateAsync(HelloCredential? credential, DeviceInfo device, CancellationToken cancellationToken) =>
            ValueTask.FromResult(credential?.Value == _goodToken
                ? AuthResult.Success(new PrincipalRef(Guid.NewGuid(), "owner"))
                : AuthResult.Fail("bad_token"));
    }

    private sealed class AllowEverything : IHttpRateLimiter
    {
        public bool TryAcquire(Guid principal, out int retryAfterSeconds)
        {
            retryAfterSeconds = 0;
            return true;
        }
    }

    private sealed class EmptyDirectory : IGitRepositoryDirectory
    {
        public Task<GitRepositoryInfo?> FindAsync(string repositoryId, CancellationToken cancellationToken) => Task.FromResult<GitRepositoryInfo?>(null);

        public Task<IReadOnlyList<GitRepositoryInfo>> ListAsync(CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<GitRepositoryInfo>>([]);
    }

    /// <summary>The read routes resolve this service before the guard runs, so it must be registered; the guard tests never reach it.</summary>
    private sealed class UnusedReadService : IGitReadService
    {
        public Task<GitPrPageDto> ListPrsAsync(RepoRef repo, PrState? state, int page, int? pageSize, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<GitPrDetailDto> GetPrAsync(PrRef pr, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<GitPrFileDto>> GetFilesAsync(PrRef pr, string headSha, CancellationToken cancellationToken) => throw new NotSupportedException();

        public Task<IReadOnlyList<GitCheckDto>> GetChecksAsync(PrRef pr, CancellationToken cancellationToken) => throw new NotSupportedException();
    }

    private sealed class RefusingMergeGate : IOwnerSignedMergeGate
    {
        public Task MergeAsync(OwnerMergeApproval approval, MergeRequest merge, CancellationToken cancellationToken) =>
            throw new MergeNotApprovedException("refused");
    }
}
