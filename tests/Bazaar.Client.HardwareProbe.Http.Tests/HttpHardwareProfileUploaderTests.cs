using System.Net;
using System.Text;
using System.Text.Json;
using Bazaar.Contracts.HardwareProbe;

namespace Bazaar.Client.HardwareProbe.Http.Tests;

public class HttpHardwareProfileUploaderTests
{
    private static readonly HardwareProbeJsonContext _json = HardwareProbeJsonContext.Default;
    private static readonly DateTimeOffset _at = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);

    private sealed class StubHandler(Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public List<(HttpMethod Method, string Path, string? Auth, string Body)> Seen { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = request.Content is null ? string.Empty : await request.Content.ReadAsStringAsync(cancellationToken);
            Seen.Add((request.Method, request.RequestUri!.AbsolutePath, request.Headers.Authorization?.ToString(), body));
            return respond(request);
        }
    }

    private static HttpHardwareProfileUploader Uploader(StubHandler handler) =>
        new(new HttpClient(handler) { BaseAddress = new Uri("https://bazaar.test/") }, () => "tok");

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static HardwareProfileDto Profile() =>
        new("dev-1", 2, _at, "desktop", "os_probe", [new HardwareFactDto("cpu", "cpu:0", "cores", "8", "client.runtime", "reported")], ["lspci.missing"]);

    private static TierReport Report() =>
        new("dev-1", 2, 1, "uncalibrated", false, "desktop", [new AxisTierDto("compute", "standard", false)]);

    [Fact]
    public async Task Posts_the_profile_with_the_bearer_credential_and_returns_the_tier_report()
    {
        var handler = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(JsonSerializer.Serialize(Report(), _json.TierReport), Encoding.UTF8, "application/json"),
        });

        var report = await Uploader(handler).UploadAsync(Profile(), Ct);

        Assert.Equal("standard", report!.Axes[0].Tier);
        Assert.False(report.Calibrated);
        var seen = handler.Seen[0];
        Assert.Equal((HttpMethod.Post, "/api/hardware/v1/profile", "Bearer tok"), (seen.Method, seen.Path, seen.Auth));
        // The wire is snake_case.
        Assert.Contains("\"device_id\":\"dev-1\"", seen.Body);
        Assert.Contains("\"device_key\":\"cpu:0\"", seen.Body);
    }

    [Theory]
    [InlineData(HttpStatusCode.Forbidden)]
    [InlineData(HttpStatusCode.BadRequest)]
    [InlineData(HttpStatusCode.RequestEntityTooLarge)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    public async Task A_refused_upload_returns_null_so_the_cached_tier_stays(HttpStatusCode status)
    {
        Assert.Null(await Uploader(new StubHandler(_ => new HttpResponseMessage(status))).UploadAsync(Profile(), Ct));
    }

    [Fact]
    public async Task No_connection_and_a_bad_body_return_null()
    {
        Assert.Null(await Uploader(new StubHandler(_ => throw new HttpRequestException("down"))).UploadAsync(Profile(), Ct));
        var junk = new StubHandler(_ => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("<html/>", Encoding.UTF8, "application/json") });

        Assert.Null(await Uploader(junk).UploadAsync(Profile(), Ct));
    }
}
