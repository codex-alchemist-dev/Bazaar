using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Security.Principal;

namespace ConfinedSpike;

internal static class Program
{
    static int Main(string[] args)
    {
        // Never let a failing child raise a hard-error or WER dialog on the owner's screen (inherited by children).
        Native.SetErrorMode(0x0001 | 0x0002 | 0x0004 | 0x8000);
        if (args.Length > 0 && args[0] == "child") { try { return Child.Run(args[1..]); } catch (Exception e) { File.WriteAllText(Path.Combine(args[2], "crash.txt"), e.ToString()); return 99; } }
        if (args.Length > 0 && args[0] == "stub") return Stub.Run(args[1..]);
        if (args.Length > 0 && args[0] == "cleanup") return Cleanup();
        if (args.Length > 0 && args[0] == "selftest") return SelfProbe.Run(args[1..]);
        Console.WriteLine("usage: ConfinedSpike selftest [--sabotage=nofilter|norestrict] [--restrict=work|work+everyone|work+users] [--smb-dir DIR --smb-unc UNC] | cleanup");
        return 2;
    }

    /// <summary>Deletes any leftover dedicated users (bzrconf*) from a crashed run.</summary>
    static int Cleanup()
    {
        foreach (var n in SelfProbe.LeftoverUsers()) { Console.WriteLine("deleting user " + n + " rc=" + Native.NetUserDel(null, n)); }
        return 0;
    }
}

internal sealed record ProbeLine(string Name, bool Ok, string Detail);

internal static class SelfProbe
{
    public static IEnumerable<string> LeftoverUsers()
    {
        var psi = new System.Diagnostics.ProcessStartInfo("net.exe", "user") { RedirectStandardOutput = true, UseShellExecute = false };
        using var p = System.Diagnostics.Process.Start(psi)!;
        var t = p.StandardOutput.ReadToEnd(); p.WaitForExit();
        return t.Split([' ', '\r', '\n', '\t'], StringSplitOptions.RemoveEmptyEntries).Where(x => x.StartsWith("bzrconf", StringComparison.Ordinal));
    }

    public static int Run(string[] a)
    {
        string Opt(string k) => a.FirstOrDefault(x => x.StartsWith("--" + k + "=", StringComparison.Ordinal))?.Split('=', 2)[1] ?? "";
        string Next(string k) { var i = Array.IndexOf(a, "--" + k); return i >= 0 && i + 1 < a.Length ? a[i + 1] : ""; }
        var sabotage = Opt("sabotage"); var restrictMode = Opt("restrict"); if (restrictMode == "") restrictMode = "broad";
        var smbDir = Next("smb-dir"); var smbUnc = Next("smb-unc");

        var root = Path.Combine(AppContext.BaseDirectory, "run-" + Guid.NewGuid().ToString("N")[..8]);
        var work = Path.Combine(root, "work"); var canary = Path.Combine(root, "canary");
        Directory.CreateDirectory(work); Directory.CreateDirectory(canary);
        File.WriteAllText(Path.Combine(canary, "readable.txt"), "host secret outside the work dir");

        LocalUser? user = null; WfpSession? wfp = null;
        var listeners = new List<TcpListener>();
        using var cts = new CancellationTokenSource();
        try
        {
            user = LocalUser.Create("bzrconf");
            Console.WriteLine($"dedicated user {user.Name} sid {user.Sid.Value}");

            var proxy = Listen(listeners); var other = Listen(listeners);
            StartTlsServer(listeners[0], cts.Token);
            Console.WriteLine($"loopback proxy (allowed) 127.0.0.1:{proxy}, other (must be blocked) 127.0.0.1:{other}");

            // Host-side positive control: the host itself reaches the "other" port, so a later refusal is the filter and not a dead listener.
            using (var c = new TcpClient()) { c.Connect(IPAddress.Loopback, other); }

            var workSid = new SecurityIdentifier($"S-1-5-117-{Random.Shared.Next(1000, 999999)}-{Random.Shared.Next(1000, 999999)}");
            var restrictSids = new List<SecurityIdentifier> { workSid };
            if (restrictMode == "work+everyone") restrictSids.Add(new SecurityIdentifier(WellKnownSidType.WorldSid, null));
            if (restrictMode == "broad") { restrictSids.Add(new SecurityIdentifier(WellKnownSidType.WorldSid, null)); restrictSids.Add(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null)); restrictSids.Add(new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null)); restrictSids.Add(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null)); }
            if (restrictMode == "work+users") restrictSids.Add(new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null));

            Launcher.GrantModify(work, user.Sid, workSid);
            Launcher.GrantModify(canary, user.Sid); // the user itself may write there; only the token restriction can stop it
            Launcher.ProtectAcl(canary, user.Sid);
            if (smbDir != "") Launcher.GrantModify(smbDir, user.Sid);
            // Let the user read the spike binaries (a fresh user may not inherit read on this tree).
            Launcher.GrantRead(AppContext.BaseDirectory.TrimEnd('\\'), user.Sid);

            if (sabotage != "nofilter")
            {
                wfp = new WfpSession(user.Sid);
                wfp.InstallEgressPolicy((ushort)proxy);
                Console.WriteLine($"WFP: {wfp.FilterCount} filters installed on SID, dynamic session");
            }
            else Console.WriteLine("SABOTAGE: WFP filters NOT installed");

            var dll = Path.Combine(AppContext.BaseDirectory, "ConfinedSpike.dll");
            var env = new Dictionary<string, string>
            {
                ["SystemRoot"] = Environment.GetEnvironmentVariable("SystemRoot")!,
                ["windir"] = Environment.GetEnvironmentVariable("SystemRoot")!,
                ["PATH"] = Environment.GetEnvironmentVariable("SystemRoot") + @"\system32;" + Environment.GetEnvironmentVariable("SystemRoot"),
                ["TEMP"] = work,
                ["TMP"] = work,
                ["USERPROFILE"] = work,
                ["APPDATA"] = work,
                ["LOCALAPPDATA"] = work,
                ["HOME"] = work,
                ["DOTNET_CLI_HOME"] = work,
                ["DOTNET_NOLOGO"] = "1",
                ["DOTNET_gcServer"] = "0",
                ["DOTNET_EnableDiagnostics"] = "0",
                ["DOTNET_TieredPGO"] = "0",
            };
            var dotnet = Path.Combine(Environment.GetEnvironmentVariable("ProgramFiles")!, "dotnet", "dotnet.exe");
            env["DOTNET_ROOT"] = Path.GetDirectoryName(dotnet)!;

            var confinedFile = Path.Combine(work, "results-confined.tsv");
            var controlFile = Path.Combine(work, "results-control.tsv");
            string Q(string x) => "\"" + x + "\"";
            string Wrap(string res) => Environment.GetEnvironmentVariable("SystemRoot") + @"\system32\cmd.exe /c " + Q(Cmd(res) + " > " + Q(res + ".out") + " 2>&1");
            string Stub(string res)
            {
                var af = Path.Combine(work, "stub.args");
                File.WriteAllLines(af, [Path.Combine(work, "stub-exit.txt"), string.Join(",", restrictSids.Select(x => x.Value)), work, Wrap(res)]);
                return Q(dotnet) + " " + Q(dll) + " stub @" + Q(af);
            }
            string Cmd(string res) => $"\"{dotnet}\" \"{dll}\" child \"{res}\" \"{work}\" \"{canary}\" {proxy} {other}" + (smbUnc != "" ? $" \"{smbUnc}\"" : "");

            if (Opt("target") == "cmd")
            {
                var sysroot = Environment.GetEnvironmentVariable("SystemRoot");
                var inner = sysroot + @"\system32\cmd.exe /c " + Q(Q(dotnet) + " " + Q(dll) + " child " + Q(confinedFile) + " " + Q(work) + " " + Q(canary) + " " + proxy + " " + other + " > " + Q(work + @"\out.txt") + " 2>&1");
                var raw = Q(dotnet) + " " + Q(dll) + " stub " + Q(Path.Combine(work, "stub-exit.txt")) + " " + Q(string.Join(",", restrictSids.Select(x => x.Value))) + " raw " + Q(work) + " " + Q(inner.Replace("\"", "\\\""));
                Launcher.Run(user, raw, work, false, restrictSids, TimeSpan.FromSeconds(90), env);
                Console.WriteLine("stub=" + (File.Exists(Path.Combine(work, "stub-exit.txt")) ? File.ReadAllText(Path.Combine(work, "stub-exit.txt")) : "none"));
                Console.WriteLine("results: " + (File.Exists(confinedFile) ? File.ReadAllText(confinedFile) : "none"));
                Console.WriteLine("out.txt: " + (File.Exists(Path.Combine(work, "out.txt")) ? File.ReadAllText(Path.Combine(work, "out.txt")) : "none"));
                return 0;
            }
            var restricted = sabotage != "norestrict";
            var r1 = Launcher.Run(user, restricted ? Stub(confinedFile) : Wrap(confinedFile), work, false, restrictSids, TimeSpan.FromSeconds(120), env);
            Console.WriteLine($"confined child: exit {r1.ExitCode} timedOut={r1.TimedOut} inJob={r1.InJob} writeRestricted={restricted} restrictingSids={restrictMode}");
            var r2 = Launcher.Run(user, Wrap(controlFile), work, false, restrictSids, TimeSpan.FromSeconds(120), env);
            Console.WriteLine($"control child (same user, unrestricted token, filters still on): exit {r2.ExitCode}");

            if (File.Exists(Path.Combine(work, "crash.txt"))) Console.WriteLine("crash: " + File.ReadAllText(Path.Combine(work, "crash.txt")));
            if (File.Exists(Path.Combine(work, "stub-exit.txt"))) Console.WriteLine("stub: " + File.ReadAllText(Path.Combine(work, "stub-exit.txt")));
            var conf = Read(confinedFile); var ctl = Read(controlFile);
            PrintTable("CONFINED (write-restricted token + WFP)", conf);
            PrintTable("CONTROL (same user, plain token, WFP still on)", ctl);

            var reasons = new List<string>();
            ProbeLine? C(string n) => conf.FirstOrDefault(x => x.Name == n);
            ProbeLine? K(string n) => ctl.FirstOrDefault(x => x.Name == n);
            void Need(string name, bool cond, string why) { if (!cond) reasons.Add($"{name}: {why}"); }
            Need("child-started", conf.Count > 0 && r1.ExitCode == 0, $"confined child produced {conf.Count} results, exit {r1.ExitCode}");
            Need("token-restricted", C("identity")?.Detail.Contains("restricted=True") == true, "token is not restricted");
            Need("write-inside-ok", C("write-workdir")?.Ok == true, "write inside the work dir failed");
            Need("write-outside-blocked", C("write-canary-dir") is { Ok: false }, "a write outside the work dir succeeded or did not run");
            Need("control-write-outside-possible", K("write-canary-dir")?.Ok == true, "positive control: the plain token could not write the canary dir either, so the probe proves nothing");
            Need("proxy-reachable", C("connect-proxy")?.Ok == true, "the allowed loopback proxy was not reachable");
            foreach (var n in new[] { "connect-loopback-other-port", "connect-ipv6-loopback", "connect-external-192.0.2.1" })
                Need(n + "-blocked", C(n) is { Ok: false } x && x.Detail.Contains("AccessDenied"), "not refused by the filter (want AccessDenied/10013)");
            Need("listen-blocked", C("listen-loopback") is { Ok: false }, "the user could listen");
            var tested = reasons.Count == 0;
            Console.WriteLine();
            Console.WriteLine($"SELF-PROBE RESULT: Tested={tested}" + (tested ? "" : "  (fail closed; no run would start)"));
            foreach (var r in reasons) Console.WriteLine("  - " + r);
            return tested ? 0 : 1;
        }
        finally
        {
            cts.Cancel();
            foreach (var l in listeners) l.Stop();
            wfp?.Dispose();
            user?.Dispose();
            try { Directory.Delete(root, true); } catch (Exception e) { Console.WriteLine("cleanup: could not delete " + root + ": " + e.Message); }
        }
    }

    static int Listen(List<TcpListener> l)
    {
        var t = new TcpListener(IPAddress.Loopback, 0); // never 0.0.0.0
        t.Start(); l.Add(t); return ((IPEndPoint)t.LocalEndpoint).Port;
    }

    static void StartTlsServer(TcpListener l, CancellationToken ct)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=localhost", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var tmp = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-5), DateTimeOffset.UtcNow.AddHours(1));
        var cert = X509CertificateLoader.LoadPkcs12(tmp.Export(X509ContentType.Pfx), null);
        _ = Task.Run(async () =>
        {
            while (!ct.IsCancellationRequested)
            {
                TcpClient c;
                try { c = await l.AcceptTcpClientAsync(ct); } catch { return; }
                _ = Task.Run(async () =>
                {
                    try { using var ssl = new SslStream(c.GetStream()); await ssl.AuthenticateAsServerAsync(cert); await ssl.WriteAsync(new byte[] { 1 }); }
                    catch { }
                    finally { c.Dispose(); }
                });
            }
        });
    }

    static List<ProbeLine> Read(string file) =>
        !File.Exists(file) ? [] : File.ReadAllLines(file).Select(l => l.Split('\t', 3)).Where(p => p.Length == 3).Select(p => new ProbeLine(p[0], p[1] == "OK", p[2])).ToList();

    static void PrintTable(string title, List<ProbeLine> rows)
    {
        Console.WriteLine($"\n== {title} ==");
        if (rows.Count == 0) Console.WriteLine("(no results written)");
        foreach (var r in rows) Console.WriteLine($"{r.Name,-32} {(r.Ok ? "OK  " : "FAIL")} {r.Detail}");
    }
}
