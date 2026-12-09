namespace Bazaar.Server.Vms.Environments;

/// <summary>
/// The repository reads and writes the VM module's core components use: the stores, the reconciler, the backend backfill and the
/// cross-module directories. The production implementation is <c>EnvironmentRepository</c> in <c>Bazaar.Server.Vms.Postgres</c>.
/// Callers that need the golden image, checkpoint, mount or exec-log tables use that class directly.
/// </summary>
public interface IEnvironmentRepository : IEnvironmentVmReader, IGoldenImageLookup
{
    /// <summary>Reads one VM by id, or null when there is none.</summary>
    Task<EnvironmentVmRecord?> GetVmAsync(Guid id, CancellationToken ct = default);

    /// <summary>Inserts a VM row. Ids and timestamps come from the caller.</summary>
    Task InsertVmAsync(EnvironmentVmRecord vm, CancellationToken ct = default);

    /// <summary>Lists every VM that is not retired, oldest first.</summary>
    Task<IReadOnlyList<EnvironmentVmRecord>> ListNonRetiredVmsAsync(CancellationToken ct = default);

    /// <summary>Moves a VM from <paramref name="expectedState"/> to <paramref name="newState"/> only if it is still there (compare-and-set).</summary>
    Task<bool> TryUpdateVmStateAsync(Guid vmId, VmState expectedState, VmState newState, DateTimeOffset now, CancellationToken ct = default);

    /// <summary>Records the backend's handle and its backend key for a VM. Returns false when no VM has that id.</summary>
    Task<bool> SetBackendRefAsync(Guid vmId, string backendRef, string? backend, DateTimeOffset now, string? guestInterface = null, CancellationToken ct = default);

    /// <summary>Counts golden images whose backend key is still NULL (rows written before the router).</summary>
    Task<int> CountGoldenImagesWithoutBackendAsync(CancellationToken ct = default);

    /// <summary>Counts VMs whose backend key is still NULL (rows written before the router).</summary>
    Task<int> CountVmsWithoutBackendAsync(CancellationToken ct = default);

    /// <summary>Sets the backend key on golden images that have none. Returns the number of rows changed.</summary>
    Task<int> BackfillGoldenImageBackendAsync(string backend, CancellationToken ct = default);

    /// <summary>Sets the backend key on VMs that have none. Returns the number of rows changed.</summary>
    Task<int> BackfillVmBackendAsync(string backend, CancellationToken ct = default);
}
