using Bazaar.Server.Vms.Environments;

namespace Bazaar.Server.Vms.Lifecycle;

/// <summary>Production <see cref="IEnvironmentVmStore"/>: a thin wrapper over <see cref="IEnvironmentRepository"/>.</summary>
public sealed class EnvironmentVmStore(IEnvironmentRepository repository) : IEnvironmentVmStore
{
    public Task<EnvironmentVmRecord?> GetAsync(Guid vmId, CancellationToken ct) =>
        repository.GetVmAsync(vmId, ct);

    public Task InsertAsync(EnvironmentVmRecord vm, CancellationToken ct) =>
        repository.InsertVmAsync(vm, ct);

    public Task<bool> TryUpdateStateAsync(Guid vmId, VmState expected, VmState newState, DateTimeOffset now, CancellationToken ct) =>
        repository.TryUpdateVmStateAsync(vmId, expected, newState, now, ct);

    public Task<bool> SetBackendRefAsync(Guid vmId, string backendRef, string? backend, DateTimeOffset now, string? guestInterface = null, CancellationToken ct = default) =>
        repository.SetBackendRefAsync(vmId, backendRef, backend, now, guestInterface, ct);
}
