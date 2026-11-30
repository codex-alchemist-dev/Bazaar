using System.Net;
using System.Net.Sockets;
using Cdax.Kodo.Sentinel;

namespace Bazaar.Kodo.Sentinel.Tests;

public class LoopbackStatusServerTests
{
    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        int port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static async Task<HttpResponseMessage> GetWithRetry(HttpClient client, string url, HttpMethod method, CancellationToken ct)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return await client.SendAsync(new HttpRequestMessage(method, url), ct);
            }
            catch (HttpRequestException) when (attempt < 50)
            {
                await Task.Delay(50, ct);
            }
        }
    }

    [Fact]
    public async Task It_serves_the_status_file_on_get_status_and_nothing_else()
    {
        var ct = TestContext.Current.CancellationToken;
        using var dir = new TempDirectory();
        Directory.CreateDirectory(dir.Path);
        File.WriteAllText(Path.Combine(dir.Path, SentinelLayout.StatusFileName), "{\"phase\":\"running\"}");
        int port = FreePort();
        var server = new LoopbackStatusServer(dir.Path, port);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task running = server.Run(port, stop.Token);
        using var client = new HttpClient();

        var ok = await GetWithRetry(client, $"http://127.0.0.1:{port}/status", HttpMethod.Get, ct);
        Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        Assert.Equal("{\"phase\":\"running\"}", await ok.Content.ReadAsStringAsync(ct));
        Assert.Equal(HttpStatusCode.NotFound, (await GetWithRetry(client, $"http://127.0.0.1:{port}/other", HttpMethod.Get, ct)).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await GetWithRetry(client, $"http://127.0.0.1:{port}/status", HttpMethod.Post, ct)).StatusCode);

        await stop.CancelAsync();
        await running;
    }

    [Fact]
    public async Task A_missing_status_file_answers_503_not_an_empty_success()
    {
        var ct = TestContext.Current.CancellationToken;
        using var dir = new TempDirectory();
        int port = FreePort();
        var server = new LoopbackStatusServer(dir.Path, port);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        Task running = server.Run(port, stop.Token);
        using var client = new HttpClient();

        Assert.Equal(HttpStatusCode.ServiceUnavailable, (await GetWithRetry(client, $"http://127.0.0.1:{port}/status", HttpMethod.Get, ct)).StatusCode);

        await stop.CancelAsync();
        await running;
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(65536)]
    public void The_options_reject_a_port_outside_the_range(int port)
    {
        var options = new SentinelOptions { RuntimeRoot = "/rt", DataRoot = "/data", TrustedKeysFile = "k", LoopbackPort = port };

        Assert.Contains("LoopbackPort", options.Validate());
    }
}
