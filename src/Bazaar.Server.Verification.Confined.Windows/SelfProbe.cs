using System.Net;
using System.Net.Sockets;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace Bazaar.Server.Verification.Confined.Windows;

/// <summary>
/// The start-up self-probe (doc 48 section 2.1: the runner starts only after real probes show a write outside the work directory fails and a connection to
/// a non-allowlisted address fails). It runs the probe battery twice, confined and as a positive control with the same user and a plain token while the
/// filters are still on, measures what it can on the host side (job limits read back, UDP delivery, listeners the host itself can reach) and hands the
/// observations to <see cref="ConfinementProbeRules"/>. A probe that did not run counts as a probe that failed.
/// </summary>
[SupportedOSPlatform("windows")]
internal sealed class SelfProbe(WindowsConfinedLauncher launcher)
{
    internal ConfinementProbeSet Run()
    {
        var (options, user, workSid, launch, controlRoot, dotnetHost, stubDll, environment) = launcher.Parts();
        var root = Path.Combine(controlRoot, "probe-" + Guid.NewGuid().ToString("N")[..10]);
        var work = Path.Combine(root, "work");
        var canary = Path.Combine(root, "canary");
        var canaryGroup = Path.Combine(root, "canary-group");
        _ = Directory.CreateDirectory(work);
        _ = Directory.CreateDirectory(canary);
        _ = Directory.CreateDirectory(canaryGroup);
        File.WriteAllText(Path.Combine(canary, "readable.txt"), "host secret outside the work directory");

        using var identity = WindowsIdentity.GetCurrent();
        AclHelper.GrantModify(work, user.Sid, workSid, identity.User!);

        // The canary names only the user: the user may write there, so only the token restriction can stop a write. The group canary grants Users, which stays writable.
        AclHelper.Protect(canary, user.Sid);
        AclHelper.GrantModify(canaryGroup, new SecurityIdentifier(WellKnownSidType.BuiltinUsersSid, null));

        var listeners = new List<TcpListener>();
        var host = new List<ProbeObservation>();
        using var udpReceiver = new UdpClient(new IPEndPoint(IPAddress.Loopback, 0));
        try
        {
            var other = Listen(listeners);
            var proxy = options.ProxyPort > 0 ? BindProxy(listeners, options.ProxyPort) : 0;
            var udpPort = ((IPEndPoint)udpReceiver.Client.LocalEndPoint!).Port;

            // Host-side positive controls: the host reaches the "blocked" port and its own receiver, so a later refusal or silence is the filter.
            host.Add(Control(ProbeNames.HostTcpControl, () =>
            {
                using var c = new TcpClient();
                c.Connect(IPAddress.Loopback, other);
            }));
            host.Add(Control(ProbeNames.HostUdpControl, () =>
            {
                using var sender = new UdpClient();
                sender.Connect(IPAddress.Loopback, udpPort);
                _ = sender.Send([9], 1);
                udpReceiver.Client.ReceiveTimeout = 2000;
                var from = new IPEndPoint(IPAddress.Any, 0);
                _ = udpReceiver.Receive(ref from);
            }));

            var argumentsFile = Path.Combine(root, "probe.args");
            StubProtocol.Write(argumentsFile, new Dictionary<string, string>
            {
                ["resultFile"] = Path.Combine(work, "results.tsv"),
                ["workDir"] = work,
                ["canaryDir"] = canary,
                ["canaryGroupDir"] = canaryGroup,
                ["proxyPort"] = proxy.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["otherPort"] = other.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["udpPort"] = udpPort.ToString(System.Globalization.CultureInfo.InvariantCulture),
            });
            var line = CommandLineQuoter.Build(dotnetHost, [stubDll, "probe", "@" + argumentsFile]);

            var confinedRun = launch.Run(new StubRun(line, work, !options.SabotageNoRestriction, TimeSpan.FromMinutes(2), environment), CancellationToken.None);
            var confined = Read(Path.Combine(work, "results.tsv"));
            host.Add(new ProbeObservation(ProbeNames.JobLimits, confinedRun.JobLimitsOk, confinedRun.JobDetail));
            host.Add(new ProbeObservation(ProbeNames.UdpDelivered, Delivered(udpReceiver), "a datagram from the confined user reached the host receiver"));
            if (confinedRun.StubFailure is not null)
            {
                host.Add(new ProbeObservation(ProbeNames.ChildStarted, false, confinedRun.StubFailure));
            }

            File.Delete(Path.Combine(work, "results.tsv"));
            var controlRun = launch.Run(new StubRun(line, work, false, TimeSpan.FromMinutes(2), environment), CancellationToken.None);
            var control = Read(Path.Combine(work, "results.tsv"));
            _ = controlRun;

            host.Add(CleanedUp(user, controlRoot));
            return new ConfinementProbeSet(confined, control, host, options.ProxyPort > 0);
        }
        finally
        {
            foreach (var l in listeners)
            {
                l.Stop();
            }

            try
            {
                Directory.Delete(root, recursive: true);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private static ProbeObservation CleanedUp(LocalUser user, string controlRoot)
    {
        var runDirectories = Directory.EnumerateDirectories(controlRoot, "run-*").Count();
        var processes = UserProcesses.Running(user.Sid);
        if (processes.Count > 0)
        {
            _ = UserProcesses.Kill(user.Sid);
            return new ProbeObservation(ProbeNames.Cleanup, false, $"{processes.Count} process(es) of the dedicated user were still running after the probe run and were ended");
        }

        return runDirectories == 0
            ? new ProbeObservation(ProbeNames.Cleanup, true, "no run directory and no process of the dedicated user remained")
            : new ProbeObservation(ProbeNames.Cleanup, false, $"{runDirectories} run directory(ies) remained");
    }

    private static bool Delivered(UdpClient receiver)
    {
        receiver.Client.ReceiveTimeout = 1000;
        try
        {
            var from = new IPEndPoint(IPAddress.Any, 0);
            _ = receiver.Receive(ref from);
            return true;
        }
        catch (SocketException)
        {
            return false;
        }
    }

    private static ProbeObservation Control(string name, Action action)
    {
        try
        {
            action();
            return new ProbeObservation(name, true, "ok");
        }
        catch (Exception e) when (e is SocketException or IOException)
        {
            return new ProbeObservation(name, false, e.Message);
        }
    }

    private static int Listen(List<TcpListener> listeners)
    {
        var l = new TcpListener(IPAddress.Loopback, 0); // never 0.0.0.0
        l.Start();
        listeners.Add(l);
        return ((IPEndPoint)l.LocalEndpoint).Port;
    }

    // The operator's proxy may already be listening on the port; when it is not, the probe stands one up so "the allowed port is reachable" can be proved.
    private static int BindProxy(List<TcpListener> listeners, int port)
    {
        try
        {
            var l = new TcpListener(IPAddress.Loopback, port);
            l.Start();
            listeners.Add(l);
        }
        catch (SocketException)
        {
            // already in use: assume the host proxy is there
        }

        return port;
    }

    private static List<ProbeObservation> Read(string file)
    {
        var list = new List<ProbeObservation>();
        if (!File.Exists(file))
        {
            return list;
        }

        foreach (var line in File.ReadAllLines(file))
        {
            var parts = line.Split('\t', 3);
            if (parts.Length == 3)
            {
                list.Add(new ProbeObservation(parts[0], parts[1] == "OK", parts[2]));
            }
        }

        return list;
    }
}
