using Bazaar.Server.Vms.Environments;
using Cdax.Settings;

namespace Bazaar.Server.Vms.Provisioning;

/// <summary>The size of one VM of the pair (doc 16: the <c>vm.windows.*</c> and <c>vm.linux.*</c> settings).</summary>
public sealed record VmSizing(int Vcpu, int MemoryMb, int DiskCapGb);

/// <summary>What provisioning reads from the operator's settings, so the service can be tested without a settings store.</summary>
public interface IVmProvisioningSettings
{
    /// <summary>The size of a new VM of <paramref name="os"/>.</summary>
    Task<VmSizing> GetSizingAsync(VmOs os, CancellationToken ct);

    /// <summary>The <c>vm.headed_vm</c> value.</summary>
    Task<HeadedVm> GetHeadedVmAsync(CancellationToken ct);
}

/// <summary>The settings port over the settings registry's store.</summary>
public sealed class StoreVmProvisioningSettings(ISettingStore store) : IVmProvisioningSettings
{
    /// <inheritdoc />
    public async Task<VmSizing> GetSizingAsync(VmOs os, CancellationToken ct) => os switch
    {
        VmOs.Windows => new VmSizing(
            await store.GetAsync(VmSettings.WindowsVcpuKey, cancellationToken: ct).ConfigureAwait(false),
            await store.GetAsync(VmSettings.WindowsMemoryMbKey, cancellationToken: ct).ConfigureAwait(false),
            await store.GetAsync(VmSettings.WindowsDiskCapGbKey, cancellationToken: ct).ConfigureAwait(false)),
        VmOs.Linux => new VmSizing(
            await store.GetAsync(VmSettings.LinuxVcpuKey, cancellationToken: ct).ConfigureAwait(false),
            await store.GetAsync(VmSettings.LinuxMemoryMbKey, cancellationToken: ct).ConfigureAwait(false),
            await store.GetAsync(VmSettings.LinuxDiskCapGbKey, cancellationToken: ct).ConfigureAwait(false)),
        _ => throw new ArgumentOutOfRangeException(nameof(os), os, null),
    };

    /// <inheritdoc />
    public Task<HeadedVm> GetHeadedVmAsync(CancellationToken ct) => store.GetAsync(VmSettings.HeadedVmKey, cancellationToken: ct);
}

/// <summary>The doc 16 defaults, used when no settings store is registered (the module works alone).</summary>
public sealed class DefaultVmProvisioningSettings : IVmProvisioningSettings
{
    /// <inheritdoc />
    public Task<VmSizing> GetSizingAsync(VmOs os, CancellationToken ct) => Task.FromResult(os switch
    {
        VmOs.Windows => new VmSizing(VmSettings.WindowsVcpuKey.Default, VmSettings.WindowsMemoryMbKey.Default, VmSettings.WindowsDiskCapGbKey.Default),
        VmOs.Linux => new VmSizing(VmSettings.LinuxVcpuKey.Default, VmSettings.LinuxMemoryMbKey.Default, VmSettings.LinuxDiskCapGbKey.Default),
        _ => throw new ArgumentOutOfRangeException(nameof(os), os, null),
    });

    /// <inheritdoc />
    public Task<HeadedVm> GetHeadedVmAsync(CancellationToken ct) => Task.FromResult(VmSettings.HeadedVmKey.Default);
}
