using Bazaar.Server.Processes;
using Bazaar.Server.Vms.WindowsSandbox.WsbCli;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Vms.WindowsSandbox;

/// <summary>Builds the Windows Sandbox backend from its operator configuration (doc 16, "VM backend router").</summary>
public static class WindowsSandboxBackendFactory
{
    /// <summary>Configuration section for the Windows Sandbox backend. Keys: HostBaseImage (GUID), ConfigDirectory, Networking; optional CommandTimeout (default 5 minutes, a time span or seconds) and CommandOutputMaxChars (default 4 Mi) bound every wsb call.</summary>
    public const string SectionName = "Bazaar:Vms:WindowsSandbox";

    /// <summary>The configured network mode. An unset or unreadable value is <see cref="WindowsSandboxNetworking.Disable"/>.</summary>
    public static WindowsSandboxNetworking NetworkingOf(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        return Enum.TryParse<WindowsSandboxNetworking>(configuration.GetSection(SectionName)["Networking"], ignoreCase: true, out var parsed)
            ? parsed
            : WindowsSandboxNetworking.Disable;
    }

    /// <summary>The Windows Sandbox backend, or null when its section does not name a base image and a config directory.</summary>
    public static WindowsSandboxBackend? TryCreate(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(SectionName);
        var configDirectory = section["ConfigDirectory"];
        if (!Guid.TryParse(section["HostBaseImage"], out var baseImage) || string.IsNullOrWhiteSpace(configDirectory))
        {
            return null;
        }

        var networking = NetworkingOf(configuration);
        return new WindowsSandboxBackend(
            new WsbCliSandboxHost(new ProcessWsbCommandRunner(limits: BoundedProcessOptions.FromSettings(section["CommandTimeout"], section["CommandOutputMaxChars"], ProcessWsbCommandRunner.DefaultLimits)), configDirectory),
            new WindowsSandboxHostFacts(),
            new WindowsSandboxOptions(baseImage, networking));
    }
}
