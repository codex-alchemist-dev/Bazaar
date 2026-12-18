using System.Security.Cryptography;
using Bazaar.Server.CodingGit;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.Vms.Abstractions;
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
    IAgentVmDirectory? directory,
    IScopedMountStore mounts,
    IGuestMountLayoutProvider layouts,
    HostWorkShareLayout shares,
    IGuestProcessLauncher launcher,
    GuestChannelOptions channelOptions,
    GuestChannelRegistrar registrar,
    TimeProvider time,
    ILogger<ProcessGuestHost> logger,
    IGuestToolCallHandler? toolCalls = null) : BackgroundService
{
    private static readonly TimeSpan _discoveryPeriod = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan _wait = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan _maxWait = TimeSpan.FromSeconds(30);

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var tasks = options.Guests.Select(g => RunGuestAsync(g, stoppingToken)).ToList();

        // With ProvisionOnHire or ProvisionSandboxes the guests are the Linux rows this provider recorded, found in the VM store each round: a restart finds them
        // again, and a retired row stops its guest.
        var discovered = new Dictionary<Guid, CancellationTokenSource>();
        while ((options.ProvisionOnHire || options.ProvisionSandboxes) && directory is not null && !stoppingToken.IsCancellationRequested)
        {
            try
            {
                var rows = (await directory.ListRunningAsync(stoppingToken).ConfigureAwait(false))
                    .Where(v => v.Os == VmGuestOs.Linux && v.BackendRef is { } r && r.StartsWith(ProcessGuestNames.Prefix, StringComparison.Ordinal))
                    .ToDictionary(v => v.VmId);
                foreach (var gone in discovered.Keys.Where(id => !rows.ContainsKey(id)).ToList())
                {
                    await discovered[gone].CancelAsync().ConfigureAwait(false);
                    discovered.Remove(gone);
                }

                foreach (var row in rows.Values.Where(v => !discovered.ContainsKey(v.VmId) && options.Guests.All(g => g.VmId != v.VmId)))
                {
                    var stop = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    discovered[row.VmId] = stop;
                    tasks.Add(RunGuestAsync(new ProcessGuestEntry(row.AgentId, row.VmId), stop.Token));
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                LogDiscoveryFailed(logger, ex.Message);
            }

            try
            {
                await Task.Delay(_discoveryPeriod, time, stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        await Task.WhenAll(tasks).ConfigureAwait(false);
    }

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
            channel = await GuestChannel.OpenAsync(connection, new GuestHandshake(vmId, nonce), toolCalls, channelOptions, time, timeout.Token).ConfigureAwait(false);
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

    [LoggerMessage(Level = LogLevel.Warning, Message = "Process guest discovery failed: {Reason}")]
    private static partial void LogDiscoveryFailed(ILogger logger, string reason);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Process guest of VM {VmId} failed: {Reason}")]
    private static partial void LogFailed(ILogger logger, Guid vmId, string reason);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Process guest: VM {VmId} is not a live Linux VM of agent {AgentId} yet.")]
    private static partial void LogNotReady(ILogger logger, Guid vmId, Guid agentId);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Process guest: the store refused the workspace mount of VM {VmId}.")]
    private static partial void LogMountRefused(ILogger logger, Guid vmId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Process guest: VM {VmId} of agent {AgentId} is open.")]
    private static partial void LogOpen(ILogger logger, Guid vmId, Guid agentId);
}
