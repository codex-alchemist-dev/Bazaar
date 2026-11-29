using Bazaar.Server.Vms.Kvm.Virsh;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Vms.Kvm;

/// <summary>Builds the KVM backend from its operator configuration (doc 16, "VM backend router").</summary>
public static class KvmBackendFactory
{
    /// <summary>Configuration section for the KVM backend. Keys: ImageDirectory (golden image qcow2 files), VmDirectory (child disks), ConnectionUri (default qemu:///system).</summary>
    public const string SectionName = "Bazaar:Vms:Kvm";

    /// <summary>The KVM backend, or null when its section does not name an image directory and a VM directory.</summary>
    public static KvmBackend? TryCreate(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(SectionName);
        var imageDirectory = section["ImageDirectory"];
        var vmDirectory = section["VmDirectory"];
        if (string.IsNullOrWhiteSpace(imageDirectory) || string.IsNullOrWhiteSpace(vmDirectory))
        {
            return null;
        }

        var connectionUri = section["ConnectionUri"];
        var options = string.IsNullOrWhiteSpace(connectionUri)
            ? new VirshKvmOptions(vmDirectory)
            : new VirshKvmOptions(vmDirectory, connectionUri);
        return new KvmBackend(
            new VirshKvmHost(new ProcessKvmCommandRunner(), options),
            new DirectoryParentResolver(imageDirectory),
            new KvmHostFacts());
    }
}
