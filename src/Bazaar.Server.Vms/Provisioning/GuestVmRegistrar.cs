using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.Vms.Environments;
using Bazaar.Server.Vms.Ports;

namespace Bazaar.Server.Vms.Provisioning;

/// <summary>
/// <see cref="IGuestVmRegistrar"/>: writes the row of a backend-less guest (doc 16 "Rows for the process guest"). It goes through the
/// repository only, never the lifecycle service, because no backend exists to create or start anything.
/// </summary>
public sealed class GuestVmRegistrar(IEnvironmentRepository repository, IGoldenImageWriter images, TimeProvider clock) : IGuestVmRegistrar
{
    /// <summary>Id of the retired placeholder image that backend-less guests hang off.</summary>
    public static readonly Guid PlaceholderImageId = new("0f6d3c2e-7b1a-7c4e-9d52-0a1b2c3d4e5f");

    // Far from the versions a build produces, so the (os, version) key never collides with a real image.
    private const int _placeholderVersion = 1_000_000_000;

    /// <inheritdoc />
    public async Task<AgentVmInfo> EnsureRunningLinuxVmAsync(Guid agentId, string backendRef, CancellationToken ct)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backendRef);
        if (backendRef.Length > 256)
            throw new ArgumentOutOfRangeException(nameof(backendRef), "The backend reference is at most 256 characters.");

        var existing = (await repository.ListVmsForAgentAsync(agentId, ct).ConfigureAwait(false))
            .FirstOrDefault(v => v.Os == VmOs.Linux && v.State is not (VmState.Retired or VmState.Absent));
        if (existing is not null)
            return AgentVmMapping.ToInfo(existing) ?? throw new InvalidOperationException("A live VM mapped to nothing.");

        var now = clock.GetUtcNow();
        if (await repository.GetGoldenImageAsync(PlaceholderImageId, ct).ConfigureAwait(false) is null)
        {
            await images.InsertGoldenImageAsync(
                new GoldenImageRecord(PlaceholderImageId, VmOs.Linux, _placeholderVersion, new string('0', 64), "0.0.0", GoldenImageState.Retired, now),
                ct).ConfigureAwait(false);
        }

        var row = new EnvironmentVmRecord(Guid.CreateVersion7(), agentId, VmOs.Linux, PlaceholderImageId, backendRef, VmState.Running, 1, 512, 4, now, now);
        await repository.InsertVmAsync(row, ct).ConfigureAwait(false);
        return AgentVmMapping.ToInfo(row) ?? throw new InvalidOperationException("A running VM mapped to nothing.");
    }

    /// <inheritdoc />
    public async Task RetireAsync(Guid vmId, CancellationToken ct)
    {
        // Compare-and-set on the state read here; a concurrent change makes the CAS fail, so the row is read again once before giving up.
        for (var attempt = 0; attempt < 2; attempt++)
        {
            var vm = await repository.GetVmAsync(vmId, ct).ConfigureAwait(false);
            if (vm is null || vm.State == VmState.Retired)
                return;
            if (await repository.TryUpdateVmStateAsync(vmId, vm.State, VmState.Retired, clock.GetUtcNow(), ct).ConfigureAwait(false))
                return;
        }

        throw new InvalidOperationException("The VM row changed while it was being retired.");
    }
}
