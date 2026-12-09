using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Bazaar.Server.Recovery.Tests.Rig;

/// <summary>
/// The real <c>Bazaar.Server.Host</c> as an operating-system process, started the way an operator starts it (<c>migrate</c> once, then
/// run). Unlike a normal harness host it can be killed without a drain (SIGKILL, <c>TerminateProcess</c> on Windows) and started again
/// on the same database, which is the whole point of this rig.
/// </summary>
public sealed class RigHost : IAsyncDisposable
{
    private readonly Process _process;
    private readonly ConcurrentQueue<string> _log = new();

    private RigHost(Process process, int port)
    {
        _process = process;
        Port = port;
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) _log.Enqueue(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) _log.Enqueue(e.Data); };
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
    }

    public int Port { get; }

    public Uri WireUri => new($"ws://127.0.0.1:{Port}/ws");

    public Uri HttpBase => new($"http://127.0.0.1:{Port}/");

    public string Log => string.Join('\n', _log);

    public bool HasExited => _process.HasExited;

    public static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    /// <summary>Where the built host lives: the sibling output folder of this test project's own configuration.</summary>
    public static string HostDll()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Bazaar.slnx"))) dir = dir.Parent;
        if (dir is null) throw new InvalidOperationException("Bazaar.slnx not found above the test binaries.");
        var configuration = new DirectoryInfo(AppContext.BaseDirectory).Parent!.Name; // Release or Debug
        var dll = Path.Combine(dir.FullName, "src", "Bazaar.Server.Host", "bin", configuration, "net11.0", "Bazaar.Server.Host.dll");
        return File.Exists(dll) ? dll : throw new FileNotFoundException("The server host is not built.", dll);
    }

    /// <summary>Runs <c>migrate</c> to completion. Throws with the command's output when it fails.</summary>
    public static async Task MigrateAsync(IReadOnlyList<string> keys, IReadOnlyDictionary<string, string> env, CancellationToken ct)
    {
        using var process = Create(["migrate", .. keys], env);
        var output = new ConcurrentQueue<string>();
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) output.Enqueue(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) output.Enqueue(e.Data); };
        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        await process.WaitForExitAsync(ct);
        if (process.ExitCode != 0) throw new InvalidOperationException($"migrate exited {process.ExitCode}:\n{string.Join('\n', output)}");
    }

    /// <summary>Starts the host and waits until <c>/health/ready</c> answers 200, which includes the startup recovery sweep.</summary>
    public static async Task<RigHost> StartAsync(int port, IReadOnlyList<string> keys, IReadOnlyDictionary<string, string> env, TimeSpan timeout, CancellationToken ct)
    {
        var process = Create(keys, env);
        process.Start();
        var host = new RigHost(process, port);
        try
        {
            using var http = new HttpClient { BaseAddress = host.HttpBase, Timeout = TimeSpan.FromSeconds(5) };
            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                ct.ThrowIfCancellationRequested();
                if (process.HasExited) throw new InvalidOperationException($"The host exited with {process.ExitCode} before it was ready.\n{host.Log}");
                try
                {
                    using var response = await http.GetAsync("health/ready", ct);
                    if (response.StatusCode == HttpStatusCode.OK) return host;
                }
                catch (HttpRequestException)
                {
                    // Not listening yet.
                }
                catch (TaskCanceledException) when (!ct.IsCancellationRequested)
                {
                    // One slow probe.
                }

                await Task.Delay(250, ct);
            }

            throw new TimeoutException($"The host was not ready within {timeout}.\n{host.Log}");
        }
        catch
        {
            await host.DisposeAsync();
            throw;
        }
    }

    /// <summary>Kills the host and its children with no warning: no drain, no shutdown checkpoint, no lease release.</summary>
    public async Task KillAsync()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
            }
        }
        catch (InvalidOperationException)
        {
            // Already gone.
        }

        await _process.WaitForExitAsync(CancellationToken.None);
    }

    private static Process Create(IEnumerable<string> arguments, IReadOnlyDictionary<string, string> env)
    {
        var info = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        info.ArgumentList.Add(HostDll());
        foreach (var a in arguments) info.ArgumentList.Add(a);
        foreach (var (k, v) in env) info.Environment[k] = v;
        var environment = env.TryGetValue("DOTNET_ENVIRONMENT", out var named) ? named : "Production";
        info.Environment["DOTNET_ENVIRONMENT"] = environment;
        info.Environment["ASPNETCORE_ENVIRONMENT"] = environment;
        return new Process { StartInfo = info };
    }

    public async ValueTask DisposeAsync()
    {
        await KillAsync();
        _process.Dispose();
    }
}
