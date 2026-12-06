using System.Net;
using Bazaar.Contracts.Gc;
using Cdax.Kodo.Contracts;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Kodo.Tests;

/// <summary>The Kodo API's authorisation, owned by the Kodo module (it used to be inline in the host's Program.cs).</summary>
public sealed class KodoAccessGuardTests
{
    private static readonly CancellationToken _ct = TestContext.Current.CancellationToken;

    private sealed class Source : IKodoStatusSource
    {
        public bool Enabled => true;

        public KodoStatusSnapshotDto? Latest => new(KodoStatusSnapshotDto.CurrentSchemaVersion, 1, new KodoStatusDto("healthy", null, 90, DateTimeOffset.UnixEpoch, []), null, []);

        public IReadOnlyList<KodoJournalEntryView> RecentJournal(int limit) => [];

        public KodoJournalProofView? JournalProof(long sequence) => null;
    }

    private sealed class Access(bool allow) : IKodoStreamAccess
    {
        public ValueTask<bool> CanViewAsync(Guid principalId, PrincipalKind principalKind, CancellationToken cancellationToken) => ValueTask.FromResult(allow);
    }

    private static async Task<HttpStatusCode> Get(KodoAccessGuard.Authentication auth, IKodoStreamAccess? access)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddSingleton<IKodoStatusSource>(new Source());
        if (access is not null)
        {
            builder.Services.AddSingleton(access);
        }

        await using var app = builder.Build();
        app.MapBazaarKodoAuthorised(_ => ValueTask.FromResult(auth));
        await app.StartAsync(_ct);
        using var http = new HttpClient { BaseAddress = new Uri(app.Urls.First()) };
        using var response = await http.GetAsync("/api/kodo/v1/status", _ct);
        return response.StatusCode;
    }

    [Fact]
    public async Task An_authentication_failure_is_sent_as_it_is()
    {
        var status = await Get(new(null, null, Results.StatusCode(StatusCodes.Status401Unauthorized)), new Access(true));
        Assert.Equal(HttpStatusCode.Unauthorized, status);
    }

    [Fact]
    public async Task Without_an_access_service_the_caller_is_refused()
    {
        Assert.Equal(HttpStatusCode.Forbidden, await Get(new(Guid.NewGuid(), "owner", null), access: null));
    }

    [Fact]
    public async Task A_caller_without_view_access_is_refused()
    {
        Assert.Equal(HttpStatusCode.Forbidden, await Get(new(Guid.NewGuid(), "owner", null), new Access(false)));
    }

    [Fact]
    public async Task An_unknown_principal_kind_is_refused()
    {
        Assert.Equal(HttpStatusCode.Forbidden, await Get(new(Guid.NewGuid(), "not-a-kind", null), new Access(true)));
    }

    [Fact]
    public async Task A_caller_with_view_access_reaches_the_route()
    {
        Assert.Equal(HttpStatusCode.OK, await Get(new(Guid.NewGuid(), "human", null), new Access(true)));
    }
}
