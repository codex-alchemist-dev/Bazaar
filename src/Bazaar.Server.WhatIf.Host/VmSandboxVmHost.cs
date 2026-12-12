using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.VmTransport;

namespace Bazaar.Server.WhatIf.Host;

/// <summary>
/// <see cref="ISandboxVmHost"/> over the sandbox VM port (docs/design/26 section 3, "What If sandbox flow"). It provisions a sandbox VM with no
/// secrets, no mounts and egress denied, waits for the guest channel and records the repository's base commit. A failed provision leaves nothing behind.
/// </summary>
public sealed class VmSandboxVmHost : ISandboxVmHost
{
    private readonly ISandboxVmProvisioner _vms;
    private readonly IGuestChannelDirectory _channels;
    private readonly ISandboxHarness _harness;
    private readonly WhatIfHostSettings _settings;
    private readonly TimeProvider _clock;

    internal VmSandboxVmHost(
        ISandboxVmProvisioner vms,
        IGuestChannelDirectory channels,
        ISandboxHarness harness,
        SandboxSessionRegistry registry,
        WhatIfHostSettings settings,
        TimeProvider? clock = null)
    {
        _vms = vms;
        _channels = channels;
        _harness = harness;
        Registry = registry;
        _settings = settings.Validated();
        _clock = clock ?? TimeProvider.System;
    }

    internal SandboxSessionRegistry Registry { get; }

    public async Task<ISandboxSession> ProvisionAsync(SandboxVmSpec spec, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.Egress != SandboxEgress.Denied)
            throw new InvalidOperationException("A sandbox VM is provisioned with egress denied only.");

        var sandboxId = Guid.CreateVersion7();
        var result = await _vms.ProvisionAsync(new SandboxVmRequest(sandboxId, VmGuestOs.Linux), ct).ConfigureAwait(false);
        if (result.Vm is not { } vm)
            throw new InvalidOperationException($"The sandbox VM could not be provisioned: {result.Failure?.Reason}.");

        try
        {
            var channel = await WaitForChannelAsync(sandboxId, ct).ConfigureAwait(false);
            // The harness owns the guest workspace: it puts the repository checkout at RepoPath before the base commit is read.
            await _harness.PrepareWorkspaceAsync(new SandboxHarnessRequest(spec.RunId, spec.Branch, sandboxId, string.Empty), ct).ConfigureAwait(false);
            var head = await GuestCommands.RunAsync(channel, _settings.RepoPath, ["git", "rev-parse", "HEAD"], _settings.GitTimeout, 256, ct).ConfigureAwait(false);
            if (!head.Succeeded || head.Stdout.Trim() is not { Length: >= 7 } baseCommit)
                throw new InvalidOperationException("The sandbox guest has no repository checkout at the repo path.");

            var sessionId = sandboxId.ToString("D");
            Registry.Add(sessionId, new SandboxSessionState(channel, baseCommit.Trim()));
            return new VmSandboxSession(vm.VmId, sessionId, sandboxId, spec, channel, baseCommit.Trim(), _vms, _harness, Registry, _settings);
        }
        catch
        {
            await RetireQuietlyAsync(vm.VmId).ConfigureAwait(false);
            throw;
        }
    }

    private async Task<IGuestChannel> WaitForChannelAsync(Guid sandboxId, CancellationToken ct)
    {
        var deadline = _clock.GetUtcNow() + _settings.GuestWait;
        while (true)
        {
            var guest = await _channels.TryGetAsync(sandboxId.ToString("D"), GuestOs.Linux, ct).ConfigureAwait(false);
            if (guest is not null)
                return guest.Channel;
            if (_clock.GetUtcNow() >= deadline)
                throw new TimeoutException("The sandbox guest did not connect in time.");
            await Task.Delay(_settings.GuestPoll, _clock, ct).ConfigureAwait(false);
        }
    }

    private async Task RetireQuietlyAsync(Guid vmId)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await _vms.RetireAsync(vmId, cts.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The VM stays visible in the VM list (doc 16 "Sandbox VM port", failure); the earlier error is the one to report.
        }
    }
}
