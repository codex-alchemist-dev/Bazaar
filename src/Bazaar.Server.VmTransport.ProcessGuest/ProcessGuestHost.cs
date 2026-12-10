using System.Security.Cryptography;
using Bazaar.Server.CodingGit;
using Bazaar.Server.VmMounts.Abstractions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using HostWorkShareLayout = Bazaar.Server.CodingGit.IWorkShareLayout;

namespace Bazaar.Server.VmTransport.ProcessGuest;

/// <summary>
/// Keeps one guest agent process per configured guest and registers its channel (doc 16, "Process guest"). For each guest it waits until the VM
/// store holds a live Linux VM of that agent, records the read-write workspace mount, starts the agent, opens the channel over its stdio with a fresh
/// nonce and registers it through <see cref="GuestChannelRegistrar"/>, the same checks a hypervisor guest passes. When the channel or the process ends it
/// starts again with a growing wait. Stopping the host kills the children.
/// </summary>
public sealed partial class ProcessGuestHost(
    ProcessGuestOptions options,
    IAgentVmLookup vms,
    IScopedMountStore mounts,
    IGuestMountLayoutProvider layouts,
    HostWorkShareLayout shares,
    IGuestProcessLauncher launcher,
    GuestChannelOptions channelOptions,
    GuestChannelRegistrar registrar,
    TimeProvider time,
    ILogger<ProcessGuestHost> logger) : BackgroundService
{
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan _maxWait = TimeSpan.FromSeconds(30);

    /// <inheritdoc />
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(options.Guests.Select(g => RunGuestAsync(g, stoppingToken)));

    private async Task RunGuestAsync(ProcessGuestEntry guest, CancellationToken stop)
    {
        var wait = _wait;
        while (!stop.IsCancellationRequested)
        {
            try
            {
                if (await TryRunOnceAsync(guest, stop).ConfigureAwait(false))
                {
                    wait = _wait;
                }
            }
            catch (OperationCanceledException) when (stop.IsCancellationRequested)
            {
                return;
            }
            catch (Exception ex)
            {
                LogFailed(logger, guest.VmId, ex.Message);
            }

            try
            {
                await Task.Delay(wait, time, stop).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return;
            }

            wait = TimeSpan.FromTicks(Math.Min(wait.Ticks * 2, _maxWait.Ticks));
        }
    }

    /// <summary>One start. True when a channel was registered and has since ended; false when the VM or the mount was not ready.</summary>
    private async Task<bool> TryRunOnceAsync(ProcessGuestEntry guest, CancellationToken stop)
    {
        var agentVms = await vms.ListAsync(guest.AgentId, stop).ConfigureAwait(false);
        var vm = agentVms.FirstOrDefault(v => v.VmId == guest.VmId);
        if (vm is not { Retired: false, Os: GuestOs.Linux, VmName: not null })
        {
            LogNotReady(logger, guest.VmId, guest.AgentId);
            return false;
        }

        var agent = guest.AgentId.ToString("D");
        var share = Path.GetFullPath(shares.GetWorktreeRoot(agent));
        Directory.CreateDirectory(share);
        var workspace = layouts.GetLayout(GuestOs.Linux).WorkspacePath.TrimEnd('/');

        var insert = await mounts.TryInsertAsync(
            new ScopedMountRow(Guid.NewGuid(), guest.AgentId, guest.VmId, MountKind.Workspace, share, workspace, MountMode.Rw, null),
            GuestOs.Linux,
            stop).ConfigureAwait(false);
        if (insert == MountInsertResult.VmNotEligible)
        {
            LogMountRefused(logger, guest.VmId);
            return false;
        }

        var nonce = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var vmId = guest.VmId.ToString("D");
        await using var process = launcher.Start(new GuestLaunch(options.AgentCommand, vmId, nonce, share, workspace));
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stop);
        timeout.CancelAfter(TimeSpan.FromSeconds(60));
        var connection = new GuestConnection(vm.VmName, GuestTransportKind.Loopback, process.Stream);
        GuestChannel channel;
        try
        {
            // The channel owns the connection from here on and disposes it when a handshake fails.
            channel = await GuestChannel.OpenAsync(connection, new GuestHandshake(vmId, nonce), channelOptions, time, timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!stop.IsCancellationRequested)
        {
            throw new TimeoutException("The guest agent did not say Hello in time.");
        }

        await registrar.RegisterOpenedAsync(guest.VmId, agent, new GuestHandshake(vmId, nonce), channel, stop).ConfigureAwait(false);
        LogOpen(logger, guest.VmId, guest.AgentId);
        await Task.WhenAny(channel.Completion, process.Exited).WaitAsync(stop).ConfigureAwait(false);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Process guest of VM {VmId} failed: {Reason}")]
    private static partial void LogFailed(ILogger logger, Guid vmId, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Process guest: VM {VmId} is not a live Linux VM of agent {AgentId} yet.")]
    private static partial void LogNotReady(ILogger logger, Guid vmId, Guid agentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Process guest: the store refused the workspace mount of VM {VmId}.")]
    private static partial void LogMountRefused(ILogger logger, Guid vmId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Process guest: VM {VmId} of agent {AgentId} is open.")]
    private static partial void LogOpen(ILogger logger, Guid vmId, Guid agentId);
}
