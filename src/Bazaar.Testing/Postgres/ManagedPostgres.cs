using System.Diagnostics;
using System.Net;
using System.Net.Sockets;

namespace Bazaar.Testing.Postgres;

/// <summary>
/// A throwaway PostgreSQL server started from locally installed binaries (<c>initdb</c> and <c>pg_ctl</c>), for hosts that cannot
/// run a container, notably the owner's Windows PC. The binary folder comes from <c>BAZAAR_TEST_PG_BIN</c>, or a known install
/// location (<c>V:\TOOL\postgres\bin</c> on Windows; <c>scripts/get-test-postgres.ps1</c> puts a server there). The data directory
/// lives under the temp folder and is deleted at exit. It refuses to run as root, as PostgreSQL itself does.
/// </summary>
internal sealed class ManagedPostgres : IAsyncDisposable
{
    public const string EnvBinDirectory = "BAZAAR_TEST_PG_BIN";

    private readonly string _bin;
    private readonly string _dataDirectory;

    private ManagedPostgres(string bin, string dataDirectory, string connectionString)
    {
        _bin = bin;
        _dataDirectory = dataDirectory;
        ConnectionString = connectionString;
    }

    public string ConnectionString { get; }

    /// <summary>The folder that holds <c>initdb</c> and <c>pg_ctl</c>, or null when no local PostgreSQL install is found.</summary>
    public static string? FindBinDirectory()
    {
        var candidates = new List<string?> { Environment.GetEnvironmentVariable(EnvBinDirectory) };
        if (OperatingSystem.IsWindows())
        {
            candidates.Add(@"V:\TOOL\postgres\bin");
        }
        else
        {
            foreach (var version in new[] { "19", "18" })
            {
                candidates.Add($"/usr/lib/postgresql/{version}/bin");
            }
        }

        var exe = OperatingSystem.IsWindows() ? ".exe" : "";
        return candidates.FirstOrDefault(c => !string.IsNullOrWhiteSpace(c)
            && File.Exists(Path.Combine(c, "initdb" + exe)) && File.Exists(Path.Combine(c, "pg_ctl" + exe)));
    }

    public static async Task<ManagedPostgres> StartAsync(string bin)
    {
        var exe = OperatingSystem.IsWindows() ? ".exe" : "";
        var data = Path.Combine(Path.GetTempPath(), "bazaar-test-pg-" + Guid.NewGuid().ToString("N"));
        await RunAsync(Path.Combine(bin, "initdb" + exe), ["-D", data, "-A", "trust", "-U", "postgres", "-E", "UTF8", "--no-sync"]).ConfigureAwait(false);

        var port = FreePort();
        var log = Path.Combine(data, "server.log");
        await RunAsync(Path.Combine(bin, "pg_ctl" + exe),
            ["-D", data, "-l", log, "-w", "-t", "60", "-o", $"-p {port} -c listen_addresses=127.0.0.1 -c fsync=off -c max_connections=300", "start"]).ConfigureAwait(false);
        return new ManagedPostgres(bin, data, $"Host=127.0.0.1;Port={port};Username=postgres;Password=x");
    }

    public async ValueTask DisposeAsync()
    {
        var exe = OperatingSystem.IsWindows() ? ".exe" : "";
        try
        {
            await RunAsync(Path.Combine(_bin, "pg_ctl" + exe), ["-D", _dataDirectory, "-m", "immediate", "-w", "stop"]).ConfigureAwait(false);
            Directory.Delete(_dataDirectory, recursive: true);
        }
        catch (Exception ex) when (ex is IOException or InvalidOperationException or UnauthorizedAccessException)
        {
            // Best-effort teardown of a throwaway server.
        }
    }

    private static int FreePort()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    private static async Task RunAsync(string file, IReadOnlyList<string> args)
    {
        var info = new ProcessStartInfo(file) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args)
        {
            info.ArgumentList.Add(a);
        }

        using var process = Process.Start(info) ?? throw new InvalidOperationException($"Could not start {file}.");
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync().ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{Path.GetFileName(file)} failed with exit code {process.ExitCode}: {await error.ConfigureAwait(false)} {await output.ConfigureAwait(false)}");
        }
    }
}
