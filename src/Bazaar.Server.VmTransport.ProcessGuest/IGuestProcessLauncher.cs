namespace Bazaar.Server.VmTransport.ProcessGuest;

/// <summary>What the launcher needs to start one guest agent.</summary>
/// <param name="AgentCommand">The agent program (absolute path; a <c>.dll</c> is run with <c>dotnet</c>).</param>
/// <param name="VmId">The VM id the agent echoes in its Hello.</param>
/// <param name="Nonce">The Hello nonce. It goes through the agent's environment, never its command line.</param>
/// <param name="HostShare">The host folder the guest sees as its workspace (the agent's work share).</param>
/// <param name="GuestWorkspacePath">Where the guest sees <paramref name="HostShare"/>; the agent's first root.</param>
public sealed record GuestLaunch(string AgentCommand, string VmId, string Nonce, string HostShare, string GuestWorkspacePath);

/// <summary>A started guest agent: the duplex stream to it and a way to end it.</summary>
public interface IRunningGuestProcess : IAsyncDisposable
{
    /// <summary>The agent's stdin and stdout as one duplex stream.</summary>
    Stream Stream { get; }

    /// <summary>Completes when the process has exited.</summary>
    Task Exited { get; }
}

/// <summary>Starts a guest agent process. The shipped launcher is Linux-only and mounts the share in a private namespace; tests substitute their own.</summary>
public interface IGuestProcessLauncher
{
    /// <summary>Starts the agent. Throws when it cannot be started.</summary>
    IRunningGuestProcess Start(GuestLaunch launch);
}
