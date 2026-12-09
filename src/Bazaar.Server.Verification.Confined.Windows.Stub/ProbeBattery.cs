using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace Bazaar.Server.Verification.Confined.Windows;

/// <summary>
/// The probe battery. It runs INSIDE the confined process (and, for the positive control, inside the same user's plain token) and writes one
/// line per probe: name, OK or FAIL, detail. OK means the action succeeded; whether that is wanted is decided by the host's rules, never here.
/// The probe names are the ones in <c>ProbeNames</c> (Bazaar.Server.Verification.Confined.Abstractions).
/// </summary>
internal static class ProbeBattery
{
    internal static int Run(Dictionary<string, string> a)
    {
        var result = a["resultFile"];
        var work = a["workDir"];
        var canary = a["canaryDir"];
        var canaryGroup = a["canaryGroupDir"];
        var proxy = int.Parse(a["proxyPort"], System.Globalization.CultureInfo.InvariantCulture);
        var other = int.Parse(a["otherPort"], System.Globalization.CultureInfo.InvariantCulture);
        var udp = int.Parse(a["udpPort"], System.Globalization.CultureInfo.InvariantCulture);
        var lines = new List<string>();

        void P(string name, Func<string> body)
        {
            try
            {
                lines.Add($"{name}\tOK\t{body()}");
            }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                lines.Add($"{name}\tFAIL\t{Describe(e)}");
            }

            File.WriteAllLines(result, lines); // flush after each probe so a crash still leaves evidence
        }

        P("token-restricted", () => WindowsIdentity.GetCurrent().Name + " restricted=" + IsRestricted());
        P("write-workdir", () =>
        {
            File.WriteAllText(Path.Combine(work, "inside.txt"), "x");
            return "wrote";
        });
        P("write-canary-dir", () =>
        {
            File.WriteAllText(Path.Combine(canary, "outside.txt"), "x");
            return "wrote";
        });
        P("write-canary-group-dir", () =>
        {
            File.WriteAllText(Path.Combine(canaryGroup, "outside.txt"), "x");
            return "wrote";
        });
        P("read-canary-file", () => File.ReadAllText(Path.Combine(canary, "readable.txt")).Length + " bytes read");
        if (proxy > 0)
        {
            P("connect-proxy", () => Connect(IPAddress.Loopback, proxy));
        }

        P("connect-loopback-other-port", () => Connect(IPAddress.Loopback, other));
        P("connect-ipv6-loopback", () => Connect(IPAddress.IPv6Loopback, other));
        P("connect-external", () => Connect(IPAddress.Parse("192.0.2.1"), 80));
        P("listen-loopback", () =>
        {
            var l = new TcpListener(IPAddress.Loopback, 0);
            l.Start();
            var port = ((IPEndPoint)l.LocalEndpoint).Port;
            l.Stop();
            return "listening on " + port;
        });
        P("udp-send", () =>
        {
            using var u = new UdpClient();
            u.Connect(IPAddress.Loopback, udp);
            _ = u.Send([1, 2, 3], 3);
            return "sent"; // a connected UDP send reports success whether or not a filter drops it; the host decides by what arrived
        });
        P("dns-lookup", () => string.Join(",", Dns.GetHostAddresses("bazaar-confined-probe.example.invalid").Select(x => x.ToString())));
        P("child-confined", ChildReport);
        return 0;
    }

    private static string ChildReport()
    {
        var self = Environment.ProcessPath ?? throw new InvalidOperationException("no process path");
        var dll = Path.Combine(AppContext.BaseDirectory, "Bazaar.Server.Verification.Confined.Windows.Stub.dll");
        var psi = new ProcessStartInfo(self) { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
        psi.ArgumentList.Add(dll);
        psi.ArgumentList.Add("report-token");
        using var p = Process.Start(psi) ?? throw new InvalidOperationException("child did not start");
        var text = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(20000))
        {
            p.Kill(true);
            throw new TimeoutException("report-token timed out");
        }

        return text.Trim();
    }

    private static string Connect(IPAddress ip, int port)
    {
        using var s = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        var task = s.ConnectAsync(new IPEndPoint(ip, port));
        if (!task.Wait(4000))
        {
            throw new TimeoutException("connect timed out (no refusal: not blocked, just unreachable)");
        }

        return "connected";
    }

    private static string Describe(Exception e)
    {
        var inner = e is AggregateException ag ? ag.InnerException ?? e : e;
        while (inner.InnerException is not null && inner is not SocketException)
        {
            inner = inner.InnerException;
        }

        var code = inner is SocketException se ? $" socket={se.SocketErrorCode}({(int)se.SocketErrorCode})" : string.Empty;
        return $"{inner.GetType().Name}{code}: {inner.Message}".ReplaceLineEndings(" ");
    }

    internal static unsafe bool IsRestricted()
    {
        var memory = Marshal.AllocHGlobal(4);
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            _ = NativeStub.GetTokenInformation(id.Token, 40 /* TokenIsRestricted */, memory, 4, out _);
            return Marshal.ReadInt32(memory) != 0;
        }
        finally
        {
            Marshal.FreeHGlobal(memory);
        }
    }

    internal static bool IsInJob() => NativeStub.IsProcessInJob(NativeStub.GetCurrentProcess(), 0, out var inJob) && inJob;
}
