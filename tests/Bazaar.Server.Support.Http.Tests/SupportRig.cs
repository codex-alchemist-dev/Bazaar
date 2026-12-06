using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json.Serialization.Metadata;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.StatusIncidents;
using Bazaar.Server.StatusIncidents.Abstractions;
using Bazaar.Server.Support.Abstractions;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.Support.Http.Tests;

internal sealed class RecordingAudit : IAuditLog
{
    public List<AuditEntry> Entries { get; } = [];

    public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
    {
        Entries.Add(e);
        return Task.CompletedTask;
    }
}

internal sealed class GrantingCaps : ISupportCapabilityChecker
{
    public HashSet<(string Actor, string Cap)> Grants { get; } = [];

    public void Grant(Principal who, params string[] caps)
    {
        foreach (var c in caps)
        {
            Grants.Add((who.ToString(), c));
        }
    }

    public ValueTask<bool> HasAsync(Principal actor, string capability, CancellationToken ct) =>
        ValueTask.FromResult(Grants.Contains((actor.ToString(), capability)));
}

internal sealed class FixedResolver(TicketLinkKind kind, LinkResolution answer) : ITicketLinkResolver
{
    public TicketLinkKind Kind => kind;

    public ValueTask<LinkResolution> ResolveAsync(string reference, Principal viewer, CancellationToken ct) => ValueTask.FromResult(answer);
}

internal sealed class FakeAuth : IConnectionAuthenticator
{
    public ValueTask<AuthResult> AuthenticateAsync(HelloCredential? credential, DeviceInfo device, CancellationToken cancellationToken) =>
        ValueTask.FromResult(credential?.Value is { } token && SupportRig.Callers.TryGetValue(token, out var caller) ? AuthResult.Success(caller) : AuthResult.Fail("no"));
}

/// <summary>The real ticket service and in-memory store behind the real routes, with a fake bearer check and fake capability grants.</summary>
internal sealed class SupportRig : IAsyncDisposable
{
    public static readonly PrincipalRef Owner = new(Guid.Parse("00000000-0000-0000-0000-0000000000a1"), "owner");
    public static readonly PrincipalRef Staff = new(Guid.Parse("00000000-0000-0000-0000-0000000000a2"), "human");
    public static readonly PrincipalRef Member = new(Guid.Parse("00000000-0000-0000-0000-0000000000a3"), "human");
    public static readonly PrincipalRef Other = new(Guid.Parse("00000000-0000-0000-0000-0000000000a4"), "human");
    public static readonly PrincipalRef NoFile = new(Guid.Parse("00000000-0000-0000-0000-0000000000a5"), "human");
    public static readonly PrincipalRef Agent = new(Guid.Parse("00000000-0000-0000-0000-0000000000a6"), "agent");
    public static readonly PrincipalRef Service = new(Guid.Parse("00000000-0000-0000-0000-0000000000a7"), "service");

    public static readonly Dictionary<string, PrincipalRef> Callers = new(StringComparer.Ordinal)
    {
        ["owner"] = Owner,
        ["staff"] = Staff,
        ["member"] = Member,
        ["other"] = Other,
        ["nofile"] = NoFile,
        ["agent"] = Agent,
        ["service"] = Service,
    };

    private WebApplication? _app;

    public static Principal P(PrincipalRef who) => who.Kind == "agent" ? Principal.Agent(who.Id.ToString("N")) : Principal.User(who.Id.ToString("N"));

    public RecordingAudit Audit { get; } = new();

    public GrantingCaps Caps { get; } = new();

    public InMemoryTicketStore Store { get; } = new();

    public InMemoryStatusIncidentStore Incidents { get; } = new();

    public FakeTimeProvider Clock { get; } = new(new DateTimeOffset(2026, 12, 1, 9, 0, 0, TimeSpan.Zero));

    public HttpClient Client { get; private set; } = null!;

    public static async Task<SupportRig> StartAsync(
        IEnumerable<ITicketLinkResolver>? resolvers = null, bool withIncidentStore = true, bool storeBound = true)
    {
        var rig = new SupportRig();
        rig.Caps.Grant(P(Owner), SupportCapabilities.File, SupportCapabilities.Staff, SupportCapabilities.Reassign, SupportCapabilities.ViewAll);
        rig.Caps.Grant(P(Staff), SupportCapabilities.File, SupportCapabilities.Staff);
        rig.Caps.Grant(P(Member), SupportCapabilities.File);
        rig.Caps.Grant(P(Other), SupportCapabilities.File);
        rig.Caps.Grant(P(Agent), SupportCapabilities.File);

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        builder.Services.AddSingleton<TimeProvider>(rig.Clock);
        builder.Services.AddSingleton<IConnectionAuthenticator>(new FakeAuth());
        builder.Services.AddSingleton<ISupportCapabilityChecker>(rig.Caps);
        if (storeBound)
        {
            var service = new TicketService(
                rig.Store, new SupportAudit(rig.Audit, rig.Clock), rig.Caps, new DefaultSupportOptionsProvider(), new SupportCounters(), rig.Clock, resolvers ?? [], []);
            builder.Services.AddSingleton<ITicketService>(service);
        }
        else
        {
            // As the real module does with no store bound: resolving the service throws.
            builder.Services.AddSingleton<ITicketService>(_ => throw new InvalidOperationException("No ITicketStore is bound."));
        }

        if (withIncidentStore)
        {
            builder.Services.AddSingleton<IStatusIncidentStore>(rig.Incidents);
        }

        var app = builder.Build();
        app.MapBazaarSupportRoutes(GuardAsync);
        await app.StartAsync(TestContext.Current.CancellationToken);
        rig._app = app;
        rig.Client = app.GetTestClient();
        return rig;
    }

    // Stands in for HttpCallerGuard.Guarded: bearer check through the authenticator, 401 otherwise.
    private static async Task<IResult> GuardAsync(HttpContext http, Func<HttpContext, PrincipalRef, Task<IResult>> run)
    {
        var header = http.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
        var auth = await http.RequestServices.GetRequiredService<IConnectionAuthenticator>()
            .AuthenticateAsync(token is null ? null : new HelloCredential(token), new DeviceInfo("http", "http", string.Empty), http.RequestAborted);
        return auth.Ok && auth.Principal is not null ? await run(http, auth.Principal) : Results.StatusCode(StatusCodes.Status401Unauthorized);
    }

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token, HttpContent? body = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = body };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return Client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public static JsonContent Json<T>(T value, JsonTypeInfo<T> info) => JsonContent.Create(value, info);

    public async ValueTask DisposeAsync()
    {
        if (_app is not null)
        {
            await _app.DisposeAsync();
        }
    }
}
