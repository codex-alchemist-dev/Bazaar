using System.Net;
using Cdax.Kodo.Sentinel;
using Microsoft.Extensions.Hosting;

namespace Bazaar.Kodo.Sentinel;

/// <summary>
/// The sentinel's only network listener (doc 46 sections 5.2 and 7.8): <c>GET /status</c> on 127.0.0.1 returns the bytes of
/// <c>kodo.sentinel.status.json</c>, so a local reader without file access to the data directory can still see the watchdog. It binds
/// the IPv4 loopback address only, answers nothing else (404 for other paths, 405 for other methods), never writes, and reads the same
/// file the sentinel replaces atomically, so a reader never sees half a status. Port 0 means it is not started.
/// </summary>
public sealed class LoopbackStatusServer(string dataRoot, int port) : BackgroundService
{
    private readonly string _statusPath = Path.Combine(Path.GetFullPath(dataRoot), SentinelLayout.StatusFileName);

    /// <summary>The port actually bound once started (differs from the requested one only when that was 0 in tests via <see cref="Run"/>).</summary>
    public int BoundPort { get; private set; }

    /// <inheritdoc />
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => Run(port, stoppingToken);

    /// <summary>Serves until <paramref name="ct"/> is cancelled. The prefix is always the IPv4 loopback address.</summary>
    internal async Task Run(int listenPort, CancellationToken ct)
    {
        using var listener = new HttpListener();
        listener.Prefixes.Add($"http://127.0.0.1:{listenPort}/");
        listener.Start();
        BoundPort = listenPort;
        using CancellationTokenRegistration stop = ct.Register(listener.Stop);
        while (!ct.IsCancellationRequested)
        {
            HttpListenerContext context;
            try
            {
                context = await listener.GetContextAsync().ConfigureAwait(false);
            }
            catch (Exception) when (ct.IsCancellationRequested || !listener.IsListening)
            {
                break;
            }

            try
            {
                Answer(context);
            }
            catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException)
            {
                // A client that went away mid-answer must not stop the server.
            }
        }
    }

    private void Answer(HttpListenerContext context)
    {
        using HttpListenerResponse response = context.Response;
        if (context.Request.HttpMethod != "GET")
        {
            response.StatusCode = 405;
            response.AddHeader("Allow", "GET");
            return;
        }

        if (context.Request.Url?.AbsolutePath != "/status")
        {
            response.StatusCode = 404;
            return;
        }

        byte[] body;
        try
        {
            body = File.ReadAllBytes(_statusPath);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            response.StatusCode = 503;
            return;
        }

        response.StatusCode = 200;
        response.ContentType = "application/json";
        response.ContentLength64 = body.Length;
        response.OutputStream.Write(body, 0, body.Length);
    }
}
