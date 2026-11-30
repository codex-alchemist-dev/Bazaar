using System.Net;
using System.Text.Json;
using Bazaar.Contracts.Gc;
using Bazaar.Server.Gc.Edit;
using Bazaar.Server.Gc.Model;
using Bazaar.Server.Gc.Read;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Tests.Gc.Edit;

/// <summary><c>GET /gc/{gcId}/messages/{messageId}/versions</c> (doc 02): guard, GC read grant, window, chain checks and the reply shape.</summary>
public sealed class MessageHistoryRoutesTests
{
    private static readonly Guid _gc = Guid.Parse("0196a6f0-0000-7000-8000-000000000001");
    private static readonly Guid _message = Guid.Parse("0196a6f0-0000-7000-8000-000000000003");
    private static readonly Guid _author = Guid.Parse("0196a6f0-0000-7000-8000-000000000002");
    private static readonly Guid _member = Guid.Parse("0196a6f0-0000-7000-8000-0000000000a1");
    private static readonly Guid _stranger = Guid.Parse("0196a6f0-0000-7000-8000-0000000000a2");
    private static readonly Guid _owner = Guid.Parse("0196a6f0-0000-7000-8000-0000000000a3");
    private static readonly DateTimeOffset _t0 = new(2026, 11, 30, 10, 0, 0, TimeSpan.Zero);

    private static MessageVersionRecord V(int version, string body, long seq) =>
        new(_gc, _message, version, body, _author, seq, _t0.AddMinutes(version));

    private static readonly MessageVersionRecord[] _chain = [V(3, "third", 9), V(1, "first", 2), V(2, "second", 5)];

    /// <summary>The viewer rules in one place: the member reads in full, the owner reads in full, anyone else is refused.</summary>
    private sealed class FakeAccess(Func<Guid, PrincipalKind, GcReadGrant> rule) : IGcReadAccess
    {
        public ValueTask<GcReadGrant> GetGrantAsync(Guid gcId, GcPrincipal viewer, CancellationToken ct) =>
            ValueTask.FromResult(gcId == _gc ? rule(viewer.Id, viewer.Kind) : GcReadGrant.Denied);
    }

    private sealed class FakeVersions(IReadOnlyList<MessageVersionRecord> rows) : IGcMessageVersionSource
    {
        public Task<IReadOnlyList<MessageVersionRecord>> ListVersionsAsync(Guid gcId, Guid messageId, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<MessageVersionRecord>>(rows.Where(r => r.GcId == gcId && r.MessageId == messageId).ToArray());
    }

    private static GcReadGrant MemberOrOwner(Guid id, PrincipalKind kind) =>
        kind == PrincipalKind.Owner || id == _member ? GcReadGrant.Full : GcReadGrant.Denied;

    /// <summary>The guard stand-in: <c>X-Who</c> names the caller, none is 401, <c>rate</c> is 429.</summary>
    private static Task<IResult> Guard(HttpContext http, Func<HttpContext, Guid, string, Task<IResult>> run)
    {
        var who = http.Request.Headers["X-Who"].ToString();
        return who switch
        {
            "" => Task.FromResult(Results.Json(new { error = "unauthorized" }, statusCode: 401)),
            "rate" => Task.FromResult(Results.Json(new { error = "rate_limited" }, statusCode: 429)),
            "member" => run(http, _member, "human"),
            "stranger" => run(http, _stranger, "human"),
            "owner" => run(http, _owner, "owner"),
            _ => throw new InvalidOperationException(who),
        };
    }

    private static async Task<WebApplication> StartAsync(IGcReadAccess access, IGcMessageVersionSource versions)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Services.AddSingleton(access);
        builder.Services.AddSingleton(versions);
        var app = builder.Build();
        app.MapGcMessageHistory(Guard);
        await app.StartAsync();
        return app;
    }

    private static async Task<HttpResponseMessage> GetAsync(WebApplication app, string? who, Guid? gc = null, Guid? message = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, $"/gc/{gc ?? _gc}/messages/{message ?? _message}/versions");
        if (who is not null)
            request.Headers.Add("X-Who", who);
        return await app.GetTestClient().SendAsync(request, TestContext.Current.CancellationToken);
    }

    [Fact]
    public async Task A_member_gets_every_version_oldest_to_newest()
    {
        await using var app = await StartAsync(new FakeAccess(MemberOrOwner), new FakeVersions(_chain));

        var response = await GetAsync(app, "member");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        var root = doc.RootElement;
        Assert.Equal(_gc, root.GetProperty("gcId").GetGuid());
        Assert.Equal(_message, root.GetProperty("messageId").GetGuid());
        Assert.True(root.GetProperty("edited").GetBoolean());
        var versions = root.GetProperty("versions").EnumerateArray().ToArray();
        Assert.Equal([1, 2, 3], versions.Select(v => v.GetProperty("versionNo").GetInt32()).ToArray());
        Assert.Equal(["first", "second", "third"], versions.Select(v => v.GetProperty("text").GetString()!).ToArray());
        Assert.Equal(_author, versions[0].GetProperty("editorId").GetGuid());
        Assert.Equal(_t0.AddMinutes(2), versions[1].GetProperty("editedAt").GetDateTimeOffset());
    }

    [Fact]
    public async Task An_unedited_message_has_one_version_and_is_not_marked_edited()
    {
        await using var app = await StartAsync(new FakeAccess(MemberOrOwner), new FakeVersions([V(1, "only", 2)]));

        var response = await GetAsync(app, "member");

        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.False(doc.RootElement.GetProperty("edited").GetBoolean());
        Assert.Single(doc.RootElement.GetProperty("versions").EnumerateArray());
    }

    [Fact]
    public async Task The_owner_reads_the_history_of_a_gc_they_are_not_a_member_of()
    {
        await using var app = await StartAsync(new FakeAccess(MemberOrOwner), new FakeVersions(_chain));

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(app, "owner")).StatusCode);
    }

    [Fact]
    public async Task A_non_member_is_403_and_learns_nothing_about_the_message()
    {
        await using var app = await StartAsync(new FakeAccess(MemberOrOwner), new FakeVersions(_chain));

        var existing = await GetAsync(app, "stranger");
        var missing = await GetAsync(app, "stranger", message: Guid.NewGuid());

        Assert.Equal(HttpStatusCode.Forbidden, existing.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
        Assert.DoesNotContain("first", await existing.Content.ReadAsStringAsync(TestContext.Current.CancellationToken), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Without_a_credential_the_guard_answers_401_and_nothing_is_read()
    {
        await using var app = await StartAsync(new FakeAccess(MemberOrOwner), new FakeVersions(_chain));

        Assert.Equal(HttpStatusCode.Unauthorized, (await GetAsync(app, null)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await GetAsync(app, "rate")).StatusCode);
    }

    [Fact]
    public async Task An_unknown_message_in_a_readable_gc_is_404()
    {
        await using var app = await StartAsync(new FakeAccess(MemberOrOwner), new FakeVersions(_chain));

        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(app, "member", message: Guid.NewGuid())).StatusCode);
    }

    [Fact]
    public async Task A_grant_window_hides_versions_outside_it_and_a_message_that_starts_before_it()
    {
        // Left the GC after seq 5: versions 1 and 2 only.
        await using var through = await StartAsync(new FakeAccess((_, _) => GcReadGrant.Through(5)), new FakeVersions(_chain));
        using var doc = JsonDocument.Parse(await (await GetAsync(through, "member")).Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, doc.RootElement.GetProperty("versions").GetArrayLength());

        // A DM access grant that reads forward from seq 4: the message began at seq 2, so it is not visible.
        await using var from = await StartAsync(new FakeAccess((_, _) => GcReadGrant.From(4)), new FakeVersions(_chain));
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(from, "member")).StatusCode);
    }

    [Fact]
    public async Task A_broken_chain_is_500_and_never_a_partial_list()
    {
        await using var app = await StartAsync(new FakeAccess(MemberOrOwner), new FakeVersions([V(1, "first", 2), V(3, "third", 9)]));

        var response = await GetAsync(app, "member");

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("history_corrupt", body, StringComparison.Ordinal);
        Assert.DoesNotContain("first", body, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_gc_the_access_rules_do_not_know_is_403()
    {
        await using var app = await StartAsync(new FakeAccess(MemberOrOwner), new FakeVersions(_chain));

        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(app, "owner", gc: Guid.NewGuid())).StatusCode);
    }
}
