using Bazaar.Server.Processes;
using Bazaar.Server.Vms.HyperV.PowerShell;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Vms.HyperV;

/// <summary>Builds the Hyper-V backend from its operator configuration (doc 16, "VM backend router").</summary>
public static class HyperVBackendFactory
{
    /// <summary>Configuration section for the Hyper-V backend. Keys: ImageDirectory (golden image VHDX files), VmDirectory (child disks), ScriptDirectory; optional CommandTimeout (default 15 minutes, a time span or seconds) and CommandOutputMaxChars (default 8 Mi) bound every PowerShell call.</summary>
    public const string SectionName = "Bazaar:Vms:HyperV";

    /// <summary>The Hyper-V backend, or null when its section does not name all three directories.</summary>
    public static HyperVBackend? TryCreate(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(SectionName);
        var imageDirectory = section["ImageDirectory"];
        var vmDirectory = section["VmDirectory"];
        var scriptDirectory = section["ScriptDirectory"];
        if (string.IsNullOrWhiteSpace(imageDirectory) || string.IsNullOrWhiteSpace(vmDirectory) || string.IsNullOrWhiteSpace(scriptDirectory))
        {
            return null;
        }

        return new HyperVBackend(
            new PowerShellHyperVHost(new ProcessHyperVCommandRunner(limits: BoundedProcessOptions.FromSettings(section["CommandTimeout"], section["CommandOutputMaxChars"], ProcessHyperVCommandRunner.DefaultLimits)), scriptDirectory, vmDirectory),
            new DirectoryParentResolver(imageDirectory),
            new HyperVHostFacts());
    }
}
