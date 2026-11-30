using Cdax.Settings;

namespace Bazaar.Server.Vms.Provisioning;

/// <summary>Which VM, if any, is fully headed (<c>vm.headed_vm</c>). Wire form is the snake_case name.</summary>
public enum HeadedVm
{
    /// <summary>Both VMs are headless (the default).</summary>
    None,

    /// <summary>The Windows VM is headed.</summary>
    Windows,

    /// <summary>The Linux VM is headed.</summary>
    Linux,
}

/// <summary>
/// The <c>vm.*</c> provisioning settings from docs/design/16 (Settings table). Defaults match the doc. All are install-scoped and set by
/// the operator; the store audits every change.
/// </summary>
public static class VmSettings
{
    private static string? Positive(int value) => value < 1 ? "must be 1 or more" : null;

    /// <summary><c>vm.headed_vm</c>: which VM is fully headed on a capable server. None by default.</summary>
    public static readonly SettingKey<HeadedVm> HeadedVmKey = new(
        "vm.headed_vm", HeadedVm.None, SettingScope.Install, SettingRole.Operator,
        "Which VM of each agent's pair is fully headed: none (the default), windows or linux. Needs a capable server.");

    /// <summary><c>vm.windows.vcpu</c>.</summary>
    public static readonly SettingKey<int> WindowsVcpuKey = new(
        "vm.windows.vcpu", 2, SettingScope.Install, SettingRole.Operator, "Virtual CPUs of an agent's Windows VM.", validate: Positive);

    /// <summary><c>vm.windows.memory_mb</c>.</summary>
    public static readonly SettingKey<int> WindowsMemoryMbKey = new(
        "vm.windows.memory_mb", 4096, SettingScope.Install, SettingRole.Operator, "Memory in MiB of an agent's Windows VM.", validate: Positive);

    /// <summary><c>vm.windows.disk_cap_gb</c>.</summary>
    public static readonly SettingKey<int> WindowsDiskCapGbKey = new(
        "vm.windows.disk_cap_gb", 60, SettingScope.Install, SettingRole.Operator, "Disk cap in GiB of an agent's Windows VM.", validate: Positive);

    /// <summary><c>vm.linux.vcpu</c>.</summary>
    public static readonly SettingKey<int> LinuxVcpuKey = new(
        "vm.linux.vcpu", 2, SettingScope.Install, SettingRole.Operator, "Virtual CPUs of an agent's Linux VM.", validate: Positive);

    /// <summary><c>vm.linux.memory_mb</c>.</summary>
    public static readonly SettingKey<int> LinuxMemoryMbKey = new(
        "vm.linux.memory_mb", 2048, SettingScope.Install, SettingRole.Operator, "Memory in MiB of an agent's Linux VM.", validate: Positive);

    /// <summary><c>vm.linux.disk_cap_gb</c>.</summary>
    public static readonly SettingKey<int> LinuxDiskCapGbKey = new(
        "vm.linux.disk_cap_gb", 30, SettingScope.Install, SettingRole.Operator, "Disk cap in GiB of an agent's Linux VM.", validate: Positive);

    /// <summary>Every key this module contributes.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } =
    [
        HeadedVmKey, WindowsVcpuKey, WindowsMemoryMbKey, WindowsDiskCapGbKey, LinuxVcpuKey, LinuxMemoryMbKey, LinuxDiskCapGbKey,
    ];
}

/// <summary>The Vms module's contribution to the settings registry. The host composes it with the built-in keys.</summary>
public sealed class VmSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => VmSettings.All;
}
