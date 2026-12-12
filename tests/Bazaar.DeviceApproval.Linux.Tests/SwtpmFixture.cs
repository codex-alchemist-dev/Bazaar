using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Bazaar.DeviceApproval.Linux;

namespace Bazaar.DeviceApproval.Linux.Tests;

/// <summary>
/// A software TPM 2.0 (<c>swtpm</c>) on two loopback ports, for tests only (production never uses it). Skips when swtpm or tpm2-tools is
/// not installed. Each fixture owns its state directory and kills its process on dispose.
/// </summary>
public sealed class SwtpmFixture : IAsyncLifetime
{
    private Process? _process;
    private string? _state;

    /// <summary>Null when the tools are missing; tests then return early with <see cref="Skip"/>.</summary>
    public TpmApprovalOptions? Options { get; private set; }

    public static bool ToolsInstalled() => OnPath("swtpm") && OnPath("tpm2_sign") && OnPath("tpm2_createprimary");

    private static bool OnPath(string tool) =>
        (Environment.GetEnvironmentVariable("PATH") ?? string.Empty).Split(':').Any(d => d.Length > 0 && File.Exists(Path.Combine(d, tool)));

    public ValueTask InitializeAsync()
    {
        if (!OperatingSystem.IsLinux() || !ToolsInstalled())
        {
            return ValueTask.CompletedTask;
        }

        _state = Directory.CreateTempSubdirectory("bazaar-swtpm-").FullName;
        // The swtpm TCTI finds the control socket at the server port plus one, so both must be free.
        int server;
        int control;
        do
        {
            server = FreePort();
            control = server + 1;
        }
        while (!PortFree(control));
        var info = new ProcessStartInfo("swtpm")
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in new[]
        {
            "socket", "--tpmstate", $"dir={_state}", "--tpm2", "--ctrl", $"type=tcp,port={control},bindaddr=127.0.0.1",
            "--server", $"type=tcp,port={server},bindaddr=127.0.0.1", "--flags", "not-need-init,startup-clear",
        })
        {
            info.ArgumentList.Add(argument);
        }

        _process = Process.Start(info);
        Options = new TpmApprovalOptions(Tcti: $"swtpm:host=127.0.0.1,port={server}");
        // The socket accepts as soon as swtpm listens; wait for it.
        for (var i = 0; i < 50; i++)
        {
            try
            {
                using var probe = new TcpClient();
                probe.Connect(IPAddress.Loopback, server);
                break;
            }
            catch (SocketException)
            {
                Thread.Sleep(50);
            }
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask DisposeAsync()
    {
        try
        {
            _process?.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
        }

        _process?.Dispose();
        if (_state is not null)
        {
            try
            {
                Directory.Delete(_state, recursive: true);
            }
            catch (IOException)
            {
            }
        }

        return ValueTask.CompletedTask;
    }

    private static bool PortFree(int port)
    {
        try
        {
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            listener.Stop();
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static int FreePort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }
}
