using Bazaar.Server.Enforcement;
using Bazaar.Server.Vms.Environments;

namespace Bazaar.Server.Vms.Lifecycle;

/// <summary>
/// The VM provider (doc 16, "Data and interfaces"). Hyper-V on Windows is the first implementation. Only the server calls it,
/// never a guest. The lifecycle service checks transitions before calling it and records the state after it returns.
/// </summary>
public interface IVmBackend
{
    Task<VmHandle> CreateChildAsync(ImageVersionId parent, VmSpec spec, CancellationToken ct);

    Task StartAsync(VmHandle vm, CancellationToken ct);

    Task StopAsync(VmHandle vm, StopMode mode, CancellationToken ct);

    Task SaveStateAsync(VmHandle vm, CancellationToken ct);

    /// <summary>Takes a checkpoint. Valid only for a stopped or saved VM.</summary>
    Task<CheckpointId> CheckpointAsync(VmHandle vm, CancellationToken ct);

    Task RestoreAsync(VmHandle vm, CheckpointId id, CancellationToken ct);

    Task RetireAsync(VmHandle vm, CancellationToken ct);

    Task<VmState> GetStateAsync(VmHandle vm, CancellationToken ct);

    /// <summary>
    /// True when the backend can save a running VM's state and resume it later (Hyper-V). A backend that cannot (Windows Sandbox)
    /// keeps the default, so a pause there is a power cut and a resume boots the VM fresh.
    /// </summary>
    /// <summary>
    /// Deletes a golden image's parent disk (doc 16, "Golden image and rebase"). The caller has already checked that the image is
    /// retired and that no live child uses it; a backend only locates the disk by <paramref name="parent"/> and removes it. Deleting
    /// a disk that is already gone succeeds. <paramref name="backend"/> is the image record's backend key, which the router uses.
    /// A backend with no parent disks (a sandbox) leaves the default, which refuses.
    /// </summary>
    Task DeleteParentImageAsync(ImageVersionId parent, string? backend, CancellationToken ct) =>
        throw new NotSupportedException("This VM backend cannot delete a golden image parent disk.");

    bool SupportsSaveState => false;

    /// <summary>
    /// True when the backend that holds this VM can save its state. A single backend answers with <see cref="SupportsSaveState"/>.
    /// The router overrides it to route by the handle's backend key, so a mixed set answers per VM, and a handle with an unknown or
    /// unset key throws.
    /// </summary>
    bool SupportsSaveStateFor(VmHandle vm) => SupportsSaveState;

    /// <summary>
    /// The enforcement report for one instance kind (doc 50 section 2.1). A backend that does not report gets an all-None report,
    /// so it is never read as stronger than it is. A backend overrides this and reports only what a start-time probe has verified.
    /// </summary>
    EnforcementReport GetEnforcementReport(string instanceKind) =>
        EnforcementReport.Unreported(GetType().Name, instanceKind);
}
