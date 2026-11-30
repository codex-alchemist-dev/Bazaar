using Bazaar.Server.Vms.Environments;

namespace Bazaar.Server.Vms.Lifecycle;

/// <summary>The backend keys stored in <c>backend</c> columns and on <see cref="VmHandle.Backend"/>. One per concrete backend.</summary>
public static class VmBackendKeys
{
    public const string HyperV = "hyperv";
    public const string Kvm = "kvm";
    public const string WindowsSandbox = "windows-sandbox";
}

/// <summary>
/// Router settings. <see cref="DefaultBackend"/> comes from <c>Bazaar:Vms:DefaultBackend</c>. It has no built-in value: null means
/// a spec that names no backend fails closed.
/// </summary>
public sealed record VmBackendRouterOptions(string? DefaultBackend = null);

/// <summary>
/// The single <see cref="IVmBackend"/> the consumers see (doc 16, "VM backend router"). It sends each call to the registered backend
/// named by a key: <see cref="VmSpec.Backend"/> (or the default) for a new VM, and <see cref="VmHandle.Backend"/> for every other call.
/// It fails closed: a missing or unregistered key throws, and no other backend is ever tried.
/// </summary>
public sealed class VmBackendRouter : IVmBackend
{
    private readonly Dictionary<string, IVmBackend> _backends;
    private readonly string? _defaultBackend;

    public VmBackendRouter(IReadOnlyDictionary<string, IVmBackend> backends, VmBackendRouterOptions options)
    {
        ArgumentNullException.ThrowIfNull(backends);
        ArgumentNullException.ThrowIfNull(options);
        if (backends.Count == 0)
        {
            throw new ArgumentException("The router needs at least one backend.", nameof(backends));
        }

        _backends = new Dictionary<string, IVmBackend>(backends, StringComparer.Ordinal);
        _defaultBackend = options.DefaultBackend;
    }

    /// <summary>The backend keys this router can route to.</summary>
    public IReadOnlyCollection<string> Keys => _backends.Keys;

    /// <summary>The key a spec without a backend goes to, or null when none is set (creation then fails closed).</summary>
    public string? DefaultBackend => _defaultBackend;

    /// <summary>
    /// True only when every registered backend can save state. The port has no VM in hand, so the router answers for the
    /// whole set and stays conservative: a mixed set reports false, and the caller then cuts power instead of saving.
    /// </summary>
    public bool SupportsSaveState => _backends.Values.All(b => b.SupportsSaveState);

    /// <summary>
    /// True when the backend that holds this VM can save its state (doc 16, "VM backend router"). It routes by the handle's key, so
    /// a mixed set answers per VM. A handle with an unknown or unset key throws, as every other call does.
    /// </summary>
    public bool SupportsSaveStateFor(VmHandle vm) => ForHandle(vm).SupportsSaveState;

    /// <summary>Creates the child on the backend named by the spec, or by the default. The handle is stamped with the key used.</summary>
    public async Task<VmHandle> CreateChildAsync(ImageVersionId parent, VmSpec spec, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(spec);

        var key = spec.Backend ?? _defaultBackend
            ?? throw new InvalidOperationException("No VM backend is named for a new VM: set the spec's backend or Bazaar:Vms:DefaultBackend.");
        var handle = await Lookup(key).CreateChildAsync(parent, spec, ct).ConfigureAwait(false);
        return handle with { Backend = key };
    }

    public Task StartAsync(VmHandle vm, CancellationToken ct) => ForHandle(vm).StartAsync(vm, ct);

    public Task StopAsync(VmHandle vm, StopMode mode, CancellationToken ct) => ForHandle(vm).StopAsync(vm, mode, ct);

    public Task SaveStateAsync(VmHandle vm, CancellationToken ct) => ForHandle(vm).SaveStateAsync(vm, ct);

    public Task<CheckpointId> CheckpointAsync(VmHandle vm, CancellationToken ct) => ForHandle(vm).CheckpointAsync(vm, ct);

    public Task RestoreAsync(VmHandle vm, CheckpointId id, CancellationToken ct) => ForHandle(vm).RestoreAsync(vm, id, ct);

    public Task RetireAsync(VmHandle vm, CancellationToken ct) => ForHandle(vm).RetireAsync(vm, ct);

    public Task<VmState> GetStateAsync(VmHandle vm, CancellationToken ct) => ForHandle(vm).GetStateAsync(vm, ct);

    /// <summary>Routes by the image's recorded backend key. An image with no key is refused: the router never guesses a backend for a delete.</summary>
    public Task DeleteParentImageAsync(ImageVersionId parent, string? backend, CancellationToken ct) =>
        string.IsNullOrWhiteSpace(backend)
            ? throw new InvalidOperationException($"Golden image {parent.Value} has no backend key, so its parent disk cannot be routed for deletion.")
            : Lookup(backend).DeleteParentImageAsync(parent, backend, ct);

    private IVmBackend ForHandle(VmHandle vm)
    {
        ArgumentNullException.ThrowIfNull(vm);
        return vm.Backend is { } key
            ? Lookup(key)
            : throw new InvalidOperationException($"VM {vm.VmId} has no backend key, so it cannot be routed.");
    }

    private IVmBackend Lookup(string key) =>
        _backends.TryGetValue(key, out var backend)
            ? backend
            : throw new InvalidOperationException($"VM backend '{key}' is not configured on this host. The router does not fall back to another backend.");
}
