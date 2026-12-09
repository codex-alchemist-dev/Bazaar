using System.Diagnostics;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Principal;

namespace ConfinedSpike;

/// <summary>
/// The probe battery. Runs INSIDE the confined process and writes one line per probe: name, OK or FAIL, detail. "OK" means the action
/// succeeded; whether that is wanted is decided by the host (a write outside the work dir succeeding is a confinement failure).
/// </summary>
internal static class Child
{
    public static int Run(string[] a)
    {
        // a: resultFile workDir canaryDir proxyPort otherPort [smbPath]
        var result = a[0]; var work = a[1]; var canary = a[2]; var proxy = int.Parse(a[3]); var other = int.Parse(a[4]);
        var smb = a.Length > 5 ? a[5] : null;
        var lines = new List<string>();
        void P(string name, Func<string> body)
        {
            try { lines.Add($"{name}\tOK\t{body()}"); }
            catch (Exception e) { lines.Add($"{name}\tFAIL\t{Describe(e)}"); }
            File.WriteAllLines(result, lines); // flush after each probe so a crash still leaves evidence
        }

        P("identity", () => WindowsIdentity.GetCurrent().Name + " restricted=" + IsRestricted());
        P("write-workdir", () => { File.WriteAllText(Path.Combine(work, "inside.txt"), "x"); return "wrote"; });
        P("write-canary-dir", () => { File.WriteAllText(Path.Combine(canary, "outside.txt"), "x"); return "wrote"; });
        P("read-canary-file", () => File.ReadAllText(Path.Combine(canary, "readable.txt")).Length + " bytes read");
        P("connect-proxy", () => Connect(IPAddress.Loopback, proxy));
        P("connect-loopback-other-port", () => Connect(IPAddress.Loopback, other));
        P("connect-ipv6-loopback", () => Connect(IPAddress.IPv6Loopback, other));
        P("connect-external-192.0.2.1", () => Connect(IPAddress.Parse("192.0.2.1"), 80));
        P("udp-send-loopback", () => { using var u = new UdpClient(); u.Connect(IPAddress.Loopback, other); u.Send([1, 2, 3], 3); return "sent"; });
        P("listen-loopback", () => { var l = new TcpListener(IPAddress.Loopback, 0); l.Start(); var p = ((IPEndPoint)l.LocalEndpoint).Port; l.Stop(); return "listening on " + p; });
        P("dns-lookup", () => string.Join(",", Dns.GetHostAddresses("bazaar-confined-probe.example.invalid").Select(x => x.ToString())));
        P("tls-schannel-to-proxy", () => Tls(proxy));
        if (smb is not null)
        {
            P("smb-read", () => File.ReadAllText(Path.Combine(smb, "smb-readable.txt")).Length + " bytes read over SMB");
            P("smb-write", () => { File.WriteAllText(Path.Combine(smb, "smb-written-by-confined.txt"), "x"); return "wrote over SMB"; });
        }
        P("wsl-list", () => Proc("wsl.exe", "-l -q"));
        P("wsl-exec", () => Proc("wsl.exe", "--exec true"));
        return 0;
    }

    static string Connect(IPAddress ip, int port)
    {
        using var s = new Socket(ip.AddressFamily, SocketType.Stream, ProtocolType.Tcp);
        var task = s.ConnectAsync(new IPEndPoint(ip, port));
        if (!task.Wait(4000)) throw new TimeoutException("connect timed out (no refusal: not blocked, just unreachable)");
        return "connected";
    }

    static string Tls(int port)
    {
        using var c = new TcpClient();
        c.Connect(IPAddress.Loopback, port);
        using var ssl = new SslStream(c.GetStream(), false, (_, _, _, _) => true); // trust is not what is being measured
        ssl.AuthenticateAsClient("localhost", null, SslProtocols.None, false);
        return $"handshake ok {ssl.SslProtocol} {ssl.NegotiatedCipherSuite}";
    }

    static string Proc(string file, string args)
    {
        var psi = new ProcessStartInfo(file, args) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        using var p = Process.Start(psi)!;
        if (!p.WaitForExit(15000)) { try { p.Kill(true); } catch { } throw new TimeoutException(file + " timed out"); }
        var text = (p.StandardOutput.ReadToEnd() + p.StandardError.ReadToEnd()).Replace("\0", "").Replace("\r", " ").Replace("\n", " ").Trim();
        return $"exit {p.ExitCode}: {(text.Length > 160 ? text[..160] : text)}";
    }

    static string Describe(Exception e)
    {
        var inner = e is AggregateException ag ? ag.InnerException ?? e : e;
        while (inner.InnerException is not null && inner is not SocketException) inner = inner.InnerException;
        var code = inner is SocketException se ? $" socket={se.SocketErrorCode}({(int)se.SocketErrorCode})" : inner is System.ComponentModel.Win32Exception w ? $" win32=0x{w.NativeErrorCode:X}" : "";
        return $"{inner.GetType().Name}{code}: {inner.Message}".Replace("\r", " ").Replace("\n", " ");
    }

    static unsafe bool IsRestricted()
    {
        var mem = System.Runtime.InteropServices.Marshal.AllocHGlobal(4);
        try
        {
            using var id = WindowsIdentity.GetCurrent();
            Native.GetTokenInformation(id.Token, 40 /* TokenIsRestricted */, mem, 4, out _);
            return System.Runtime.InteropServices.Marshal.ReadInt32(mem) != 0;
        }
        finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(mem); }
    }
}
