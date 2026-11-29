using Bazaar.Server.Providers;
using Bazaar.Server.Vms.WindowsSandbox.WsbCli;

namespace Bazaar.Server.Vms.WindowsSandbox;

/// <summary>The Windows Sandbox VM provider candidates for the composition root. Empty off Windows, so no Windows type is built there.</summary>
public static class WindowsSandboxVmProviders
{
    /// <summary>How many candidates <see cref="Candidates"/> returns on Windows. The host registers one provider per candidate.</summary>
    public const int CandidateCount = 1;

    /// <summary>
    /// The VM provider candidates. Returns an empty list when the host is not Windows. The sandbox declares one instance per host, so the
    /// agent pair (which needs two) must not use it for the pair (the consuming module checks the declared limit). The host registers each
    /// candidate as an <see cref="IVmProvider"/> and picks none.
    /// </summary>
    public static IReadOnlyList<IVmProvider> Candidates(string dataRoot)
    {
        if (!OperatingSystem.IsWindows())
        {
            return [];
        }

        var configDirectory = Path.Combine(dataRoot, "vms", "windows-sandbox");
        // No base image is configured yet, so the empty id is the only parent id it could match. Any real parent is refused,
        // which keeps child creation fail closed until an operator sets the image.
        var sandbox = new WindowsSandboxBackend(
            new WsbCliSandboxHost(new ProcessWsbCommandRunner(), configDirectory),
            new WindowsSandboxHostFacts(),
            new WindowsSandboxOptions(Guid.Empty));
        return [sandbox];
    }
}
