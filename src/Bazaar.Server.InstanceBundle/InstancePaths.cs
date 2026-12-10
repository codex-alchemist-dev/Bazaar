using System.Globalization;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.InstanceBundle;

/// <summary>
/// Where the managed install keeps its files, read from the same configuration as the host. The folder rules repeat
/// <c>BundleLayout</c> in the managed PostgreSQL component (<c>{bundleRoot}/{major}/bin</c>, <c>{dataRoot}/pg/{major}/data</c>); a test keeps
/// the two equal, so this module does not reference that component.
/// </summary>
internal sealed record InstancePaths(string DataRoot, string? BootRoot, string PgBin, string PgData, int Major, int Port)
{
    private const string _defaultMajor = "18";

    /// <summary>Reads and checks the configuration. Returns a one-line refusal when the install is not a managed one.</summary>
    public static (InstancePaths? Paths, string? Refusal) Resolve(IConfiguration configuration)
    {
        var mode = configuration["Bazaar:Database:Mode"];
        if (!string.Equals(mode, "Managed", StringComparison.OrdinalIgnoreCase))
        {
            return (null, "Managed mode is off. An external database is the operator's to back up; set Bazaar:Database:Mode to Managed to use this command.");
        }

        var dataRoot = configuration["Bazaar:Host:DataRoot"];
        if (string.IsNullOrWhiteSpace(dataRoot) || !Path.IsPathFullyQualified(dataRoot))
        {
            return (null, "Bazaar:Host:DataRoot must be an absolute path.");
        }

        var bundleRoot = configuration["Bazaar:Database:BundleRoot"];
        if (string.IsNullOrWhiteSpace(bundleRoot))
        {
            return (null, "Bazaar:Database:BundleRoot is required.");
        }

        if (!int.TryParse(configuration["Bazaar:Database:Major"] ?? _defaultMajor, NumberStyles.None, CultureInfo.InvariantCulture, out var major))
        {
            return (null, "Bazaar:Database:Major is not a number.");
        }

        var port = 54320;
        if (configuration["Bazaar:Database:Port"] is { } text && !int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out port))
        {
            return (null, "Bazaar:Database:Port is not a number.");
        }

        var folder = major.ToString(CultureInfo.InvariantCulture);
        var bootRoot = configuration["Bazaar:Host:BootRoot"];
        return (new InstancePaths(
            Path.GetFullPath(dataRoot),
            string.IsNullOrWhiteSpace(bootRoot) ? null : Path.GetFullPath(bootRoot),
            Path.Combine(bundleRoot, folder, "bin"),
            Path.Combine(Path.GetFullPath(dataRoot), "pg", folder, "data"),
            major,
            port), null);
    }

    /// <summary>The platform name of a PostgreSQL tool.</summary>
    public string Tool(string name) => Path.Combine(PgBin, OperatingSystem.IsWindows() ? name + ".exe" : name);
}
