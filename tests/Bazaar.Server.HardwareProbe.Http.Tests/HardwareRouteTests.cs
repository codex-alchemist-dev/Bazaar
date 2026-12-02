using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using Bazaar.Contracts.HardwareProbe;
using Bazaar.Server.Http.Auth;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.Wire.Connection;
using Cdax.Core;
using Cdax.Core.Hosting;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.HardwareProbe.Http.Tests;

/// <summary>The hardware probe routes over the real service, the shipped tier table and a process-local store (docs/design/74 section 5.6).</summary>
public sealed class HardwareRouteTests : IAsyncLifetime
{
    private static readonly Guid _aliceId = Guid.Parse("11111111-1111-1111-1111-111111111111");
    private static readonly Guid _ownerId = Guid.Parse("33333333-3333-3333-3333-333333333333");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Audit : IAuditLog
    {
        public List<AuditEntry> Entries { get; } = [];

        public Task AppendAsync(AuditEntry e, CancellationToken ct = default)
        {
            lock (Entries)
            {
                Entries.Add(e);
            }

            return Task.CompletedTask;
        }
    }

    private readonly Audit _audit = new();
    private readonly ProcessLocalHardwareProfileStore _store = new();
    private WebApplication _app = null!;
    private HttpClient _client = null!;
    private HardwareProbeService? _service;

    public async ValueTask InitializeAsync()
    {
        _app = await BuildAsync(withService: true);
        _client = _app.GetTestClient();
    }

    public async ValueTask DisposeAsync()
    {
        await _app.DisposeAsync();
        _service?.Dispose();
    }

    private async Task<WebApplication> BuildAsync(bool withService)
    {
        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        builder.Logging.ClearProviders();
        builder.Services.AddRouting();
        if (withService)
        {
            _service = new HardwareProbeService([], _store, new TableTierSource(TierTable.LoadShipped()), [], new HardwareProbeOptions(), _audit);
            builder.Services.AddSingleton(_service);
        }

        var app = builder.Build();
        app.MapBazaarHardwareProbeRoutes(GuardAsync);
        await app.StartAsync(Ct);
        return app;
    }

    // Stands in for HttpCallerGuard.Guarded: a bearer name picks the principal, anything else is 401.
    private static Task<IResult> GuardAsync(HttpContext http, Func<HttpContext, PrincipalRef, Task<IResult>> run)
    {
        var header = http.Request.Headers.Authorization.ToString();
        var token = header.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? header[7..].Trim() : null;
        // Like HttpCallerAuthenticator, the stand-in leaves the connection's bound device on the request: "pixel-9" for alice and the
        // owner, "tablet-1" for alice-tablet, and none for the unbound tokens.
        PrincipalRef? principal = token switch
        {
            "alice" or "alice-tablet" or "alice-unbound" => new PrincipalRef(_aliceId, "human"),
            "owner" or "owner-unbound" => new PrincipalRef(_ownerId, "owner"),
            "agent" => new PrincipalRef(Guid.NewGuid(), "agent"),
            _ => null,
        };
        var bound = token switch { "alice" or "owner" => "pixel-9", "alice-tablet" => "tablet-1", _ => null };
        if (bound is not null)
        {
            http.Items[HttpCallerItems.DeviceIdKey] = bound;
        }

        return principal is null ? Task.FromResult(Results.StatusCode(StatusCodes.Status401Unauthorized)) : run(http, principal);
    }

    private static HardwareProfileDto Profile(string deviceId = "pixel-9", string deviceClass = "phone", int facts = 1) => new(
        deviceId, 7, new DateTimeOffset(2026, 11, 30, 12, 0, 0, TimeSpan.Zero), deviceClass, "os_probe",
        [.. Enumerable.Range(0, facts).Select(i => new HardwareFactDto("gpu", "gpu:pci:10de:" + i, "vram_bytes", "8589934592", "android.gl", "reported"))],
        []);

    private Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, string? token, HttpContent? body = null)
    {
        var request = new HttpRequestMessage(method, path) { Content = body };
        if (token is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return _client.SendAsync(request, Ct);
    }

    private Task<HttpResponseMessage> UploadAsync(HardwareProfileDto profile, string? token) =>
        SendAsync(HttpMethod.Post, HardwareProbeRoutes.Profile, token, JsonContent.Create(profile, HardwareProbeJsonContext.Default.HardwareProfileDto));

    private static async Task<string?> ErrorAsync(HttpResponseMessage response) =>
        (await response.Content.ReadFromJsonAsync(HardwareProbeJsonContext.Default.HardwareProbeErrorDto, Ct))?.Error;

    [Fact]
    public void The_manifest_is_an_optional_adapter_over_the_hardware_probe()
    {
        var manifest = HardwareProbeHttpComponent.ManifestDefinition;
        Assert.Equal("hardware-probe-http", manifest.Id);
        Assert.Equal(ComponentKind.Adapter, manifest.Kind);
        Assert.False(manifest.EnabledByDefault);
        Assert.Equal(["hardware-probe"], manifest.DependsOn);
    }

    [Fact]
    public async Task A_member_uploads_a_profile_and_gets_a_tier_report_and_the_recording_is_audited_as_them()
    {
        var response = await UploadAsync(Profile(), "alice");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var report = await response.Content.ReadFromJsonAsync(HardwareProbeJsonContext.Default.TierReport, Ct);
        Assert.NotNull(report);
        Assert.Equal(("pixel-9", 1, "phone"), (report.DeviceId, report.ProfileVersion, report.DeviceClass));
        Assert.NotEmpty(report.Axes);
        var recorded = Assert.Single(_audit.Entries, e => e.Kind == HardwareAuditKinds.ProfileRecorded);
        Assert.Equal(Principal.User(_aliceId.ToString("N")).ToString(), recorded.Actor);
    }

    [Theory]
    [InlineData("alice-tablet", "device_mismatch")]
    [InlineData("alice-unbound", "device_unbound")]
    [InlineData("owner-unbound", "device_unbound")]
    public async Task An_upload_for_another_device_or_without_a_device_binding_is_refused_audited_and_not_written(string token, string code)
    {
        var response = await UploadAsync(Profile(), token);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal(code, await ErrorAsync(response));
        Assert.Null(await _store.LatestAsync("pixel-9", Ct));
        Assert.DoesNotContain(_audit.Entries, e => e.Kind == HardwareAuditKinds.ProfileRecorded);
        var denied = Assert.Single(_audit.Entries, e => e.Kind == "hardware.upload.denied");
        Assert.Equal(HardwareAuditKinds.UploadDenied, denied.Kind);
        Assert.StartsWith("user:", denied.Actor, StringComparison.Ordinal);
        using var payload = System.Text.Json.JsonDocument.Parse(denied.Payload);
        Assert.Equal("pixel-9", payload.RootElement.GetProperty("claimed_device_id").GetString());
        Assert.Equal(code, payload.RootElement.GetProperty("reason").GetString());
        Assert.DoesNotContain("vram", denied.Payload, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_device_binding_comparison_ignores_case_and_a_matching_upload_is_not_denied()
    {
        var response = await UploadAsync(Profile("PIXEL-9"), "alice");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.DoesNotContain(_audit.Entries, e => e.Kind == HardwareAuditKinds.UploadDenied);
    }

    [Fact]
    public async Task A_second_upload_gets_the_next_profile_version()
    {
        await UploadAsync(Profile(), "alice");
        var again = await (await UploadAsync(Profile(), "alice")).Content.ReadFromJsonAsync(HardwareProbeJsonContext.Default.TierReport, Ct);
        Assert.Equal(2, again!.ProfileVersion);
    }

    [Fact]
    public async Task An_anonymous_caller_is_unauthorised_and_an_agent_is_denied()
    {
        Assert.Equal(HttpStatusCode.Unauthorized, (await UploadAsync(Profile(), null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await SendAsync(HttpMethod.Get, HardwareProbeRoutes.ProfileOf("pixel-9"), null)).StatusCode);

        var denied = await UploadAsync(Profile(), "agent");
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        Assert.Equal("denied", await ErrorAsync(denied));
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(HttpMethod.Get, HardwareProbeRoutes.ProfileOf("pixel-9"), "agent")).StatusCode);
        Assert.Null(await _store.LatestAsync("pixel-9", Ct));
    }

    [Theory]
    [InlineData("server", "desktop")]
    [InlineData("SERVER", "desktop")]
    [InlineData("pixel-9", "server")]
    [InlineData("pixel-9", "toaster")]
    [InlineData("has space", "phone")]
    [InlineData("../etc", "phone")]
    [InlineData("", "phone")]
    public async Task A_reserved_or_malformed_device_id_or_class_is_refused_and_nothing_is_stored(string deviceId, string deviceClass)
    {
        var response = await UploadAsync(Profile(deviceId, deviceClass), "owner");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("bad_request", await ErrorAsync(response));
        Assert.Null(await _store.LatestAsync(deviceId, Ct));
        Assert.DoesNotContain(_audit.Entries, e => e.Kind == HardwareAuditKinds.ProfileRecorded);
    }

    [Fact]
    public async Task A_malformed_body_and_an_oversized_profile_are_refused()
    {
        var garbage = await SendAsync(HttpMethod.Post, HardwareProbeRoutes.Profile, "alice", new StringContent("{not json", System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, garbage.StatusCode);

        var tooMany = await UploadAsync(Profile(facts: HardwareProbeEndpoints.MaxFacts + 1), "alice");
        Assert.True(tooMany.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.RequestEntityTooLarge);
        Assert.Null(await _store.LatestAsync("pixel-9", Ct));
    }

    [Fact]
    public async Task The_owner_reads_a_stored_profile_and_a_member_does_not()
    {
        await UploadAsync(Profile(), "alice");

        var read = await SendAsync(HttpMethod.Get, HardwareProbeRoutes.ProfileOf("pixel-9"), "owner");
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        var profile = await read.Content.ReadFromJsonAsync(HardwareProbeJsonContext.Default.HardwareProfileDto, Ct);
        Assert.Equal(("pixel-9", 1), (profile!.DeviceId, profile.Version));
        Assert.Single(profile.Facts);

        var member = await SendAsync(HttpMethod.Get, HardwareProbeRoutes.ProfileOf("pixel-9"), "alice");
        Assert.Equal(HttpStatusCode.Forbidden, member.StatusCode);
        Assert.Equal("denied", await ErrorAsync(member));
    }

    [Fact]
    public async Task An_unknown_or_malformed_device_reads_as_not_found()
    {
        var unknown = await SendAsync(HttpMethod.Get, HardwareProbeRoutes.ProfileOf("never-seen"), "owner");
        Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        Assert.Equal("not_found", await ErrorAsync(unknown));
        Assert.Equal(HttpStatusCode.NotFound, (await SendAsync(HttpMethod.Get, HardwareProbeRoutes.ProfileOf("bad id"), "owner")).StatusCode);
    }

    [Fact]
    public async Task Without_the_hardware_probe_service_the_routes_answer_unavailable()
    {
        await using var bare = await BuildAsync(withService: false);
        var client = bare.GetTestClient();
        var upload = new HttpRequestMessage(HttpMethod.Post, HardwareProbeRoutes.Profile)
        {
            Content = JsonContent.Create(Profile(), HardwareProbeJsonContext.Default.HardwareProfileDto),
        };
        upload.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "alice");
        var read = new HttpRequestMessage(HttpMethod.Get, HardwareProbeRoutes.ProfileOf("pixel-9"));
        read.Headers.Authorization = new AuthenticationHeaderValue("Bearer", "owner");

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.SendAsync(upload, Ct)).StatusCode);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await client.SendAsync(read, Ct)).StatusCode);
    }
}
