using System.Diagnostics;
using Microsoft.Extensions.Logging;

namespace Bazaar.Server.VmTransport.ProcessGuest;

/// <summary>
/// Starts the guest agent under <c>unshare --mount</c>, bind-mounts the work share at the guest workspace path inside that private namespace and
/// starts the agent with that path as its first root (doc 16, "Process guest"). The server's own mount table is not changed. Not root: the
/// namespace is a user namespace (<c>--map-root-user</c>) and the mount point has to exist already.
/// </summary>
public sealed class UnshareGuestProcessLauncher(ILogger<UnshareGuestProcessLauncher> logger) : IGuestProcessLauncher
{
    // $1 share, $2 mount point, the rest the agent program and its arguments. The agent replaces the shell.
    private const string _script = "mkdir -p \"$2\" 2>/dev/null; mount --bind \"$1\" \"$2\" && shift 2 && exec \"$@\"";

    /// <inheritdoc />
    public IRunningGuestProcess Start(GuestLaunch launch)
    {
        ArgumentNullException.ThrowIfNull(launch);
        if (!OperatingSystem.IsLinux())
        {
            throw new PlatformNotSupportedException("The process guest needs a Linux host (private mount namespace).");
        }

        var info = new ProcessStartInfo("unshare")
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
        };
        info.ArgumentList.Add("--mount");
        if (Environment.UserName != "root")
        {
            info.ArgumentList.Add("--map-root-user");
        }

        info.ArgumentList.Add("/bin/sh");
        info.ArgumentList.Add("-c");
        info.ArgumentList.Add(_script);
        info.ArgumentList.Add("sh");
        info.ArgumentList.Add(launch.HostShare);
        info.ArgumentList.Add(launch.GuestWorkspacePath);
        if (launch.AgentCommand.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
        {
            info.ArgumentList.Add("dotnet");
        }

        info.ArgumentList.Add(launch.AgentCommand);
        foreach (var argument in new[] { "--transport", "stdio", "--vm-id", launch.VmId, "--root", launch.GuestWorkspacePath })
        {
            info.ArgumentList.Add(argument);
        }

        info.Environment["BAZAAR_GUEST_NONCE"] = launch.Nonce;
        return ChildProcessGuest.Start(info, logger);
    }
}
