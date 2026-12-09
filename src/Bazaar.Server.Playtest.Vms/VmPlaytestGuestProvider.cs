using Bazaar.Server.Playtest.Abstractions;
using Bazaar.Server.VmMounts.Abstractions;
using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.VmTransport;

namespace Bazaar.Server.Playtest.Vms;

/// <summary>
/// <see cref="IPlaytestGuestProvider"/> over the sandbox VM port (doc 26 section 7, "Playtest guest provider"; doc 16 "Sandbox VM port"). One Linux
/// sandbox VM per build ref: provisioned, its channel awaited, the build copied in with each file's SHA-256, then reused while the run is active.
/// The profile is attested because the VM port guarantees no secrets and no egress, not because a caller says so.
/// </summary>
public sealed class VmPlaytestGuestProvider(
    ISandboxVmProvisioner vms,
    IGuestChannelDirectory channels,
    IPlaytestBuildSource builds,
    PlaytestVmsSettings settings,
    TimeProvider? clock = null) : IPlaytestGuestProvider, IAsyncDisposable
{
    private readonly PlaytestVmsSettings _settings = settings.Validated();
    private readonly TimeProvider _clock = clock ?? TimeProvider.System;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<string, Entry> _guests = new(StringComparer.Ordinal);

    public HostProfile Profile { get; } = new(NoSecrets: true, EgressDenied: true);

    public async Task<IPlaytestGuest> GetGuestAsync(string buildRef, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(buildRef);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await SweepAsync().ConfigureAwait(false);
            if (_guests.TryGetValue(buildRef, out var existing))
            {
                existing.LastUsed = _clock.GetUtcNow();
                return existing.Guest;
            }

            var sandbox = Guid.CreateVersion7();
            var result = await vms.ProvisionAsync(new SandboxVmRequest(sandbox, VmGuestOs.Linux), cancellationToken).ConfigureAwait(false);
            if (result.Vm is not { } vm)
                throw new PlaytestVmException($"The sandbox VM could not be provisioned: {result.Failure?.Reason}.");

            try
            {
                var channel = await WaitForChannelAsync(sandbox, cancellationToken).ConfigureAwait(false);
                await DeliverAsync(channel, buildRef, cancellationToken).ConfigureAwait(false);
                var entry = new Entry(vm.VmId, new ChannelPlaytestGuest(channel, _settings), _clock.GetUtcNow());
                _guests[buildRef] = entry;
                return entry.Guest;
            }
            catch
            {
                await RetireAsync(vm.VmId).ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var entry in _guests.Values)
                await RetireAsync(entry.VmId).ConfigureAwait(false);
            _guests.Clear();
        }
        finally
        {
            _gate.Release();
        }
    }

    private async Task SweepAsync()
    {
        var now = _clock.GetUtcNow();
        foreach (var (key, entry) in _guests.Where(g => now - g.Value.LastUsed > _settings.IdleTimeout).ToArray())
        {
            _guests.Remove(key);
            await RetireAsync(entry.VmId).ConfigureAwait(false);
        }
    }

    private async Task<IGuestChannel> WaitForChannelAsync(Guid sandbox, CancellationToken ct)
    {
        var deadline = _clock.GetUtcNow() + _settings.GuestWait;
        while (true)
        {
            var guest = await channels.TryGetAsync(sandbox.ToString("D"), GuestOs.Linux, ct).ConfigureAwait(false);
            if (guest is not null)
                return guest.Channel;
            if (_clock.GetUtcNow() >= deadline)
                throw new PlaytestVmException("The sandbox guest did not connect in time.");
            await Task.Delay(_settings.GuestPoll, _clock, ct).ConfigureAwait(false);
        }
    }

    private async Task DeliverAsync(IGuestChannel channel, string buildRef, CancellationToken ct)
    {
        var files = await builds.ListAsync(buildRef, ct).ConfigureAwait(false);
        if (files.Count > _settings.MaxFiles)
            throw new PlaytestVmException($"The build has more than {_settings.MaxFiles} files.");
        foreach (var file in files)
        {
            if (!IsSafe(file.RelativePath))
                throw new PlaytestVmException("The build holds a path that is not a plain relative path.");
            await using var content = await builds.OpenReadAsync(buildRef, file.RelativePath, ct).ConfigureAwait(false);
            await channel.PutFileAsync(_settings.ProjectRoot + "/" + file.RelativePath, content, file.Sha256, ct).ConfigureAwait(false);
        }
    }

    internal static bool IsSafe(string path) =>
        path.Length is > 0 and <= 1024 && !path.StartsWith('/') && !path.Contains('\\', StringComparison.Ordinal)
        && path.Split('/').All(s => s.Length > 0 && s is not ("." or ".."));

    // A retire failure must never mask the error that caused it, and must not be cancelled by the caller.
    private async Task RetireAsync(Guid vmId)
    {
        try
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await vms.RetireAsync(vmId, cts.Token).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // The VM stays visible in the VM list (doc 16 "Sandbox VM port", failure).
        }
    }

    private sealed class Entry(Guid vmId, IPlaytestGuest guest, DateTimeOffset lastUsed)
    {
        public Guid VmId { get; } = vmId;

        public IPlaytestGuest Guest { get; } = guest;

        public DateTimeOffset LastUsed { get; set; } = lastUsed;
    }
}
