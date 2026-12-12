using Bazaar.Server.DataVolume;
using Bazaar.Server.Hosting;
using Bazaar.Server.Setup.Storage;
using Cdax.Setup;
using Microsoft.Extensions.Configuration.EnvironmentVariables;
using Microsoft.Extensions.Configuration.Json;
using Microsoft.Extensions.FileProviders;

namespace Bazaar.Server.Host.Startup;

/// <summary>
/// Adds the optional host config files that live under the data root, which is only known after the first configuration
/// sources are read. Files: <c>config/vault.json</c> (the default Vault), <c>config/kek.json</c> (<c>Bazaar:Identity:KekProvider</c>) and <c>config/custody.json</c>
/// (<c>Bazaar:Host:KekReference</c>), written by the setup apply steps (doc 45 step 5). The file sits below environment variables, so an operator override still wins.
/// </summary>
public static class HostConfigFiles
{
    /// <summary>Path of the KEK settings file relative to the data root.</summary>
    public const string KekFileRelativePath = "config/kek.json";

    /// <summary>The KEK settings file for <paramref name="dataRoot"/>.</summary>
    public static string KekFilePath(string dataRoot) => Path.Combine(dataRoot, "config", "kek.json");

    /// <summary>
    /// Reads <c>Bazaar:Host:DataRoot</c> from what the builder already holds and inserts the KEK settings file before the
    /// first environment-variable source (or last when there is none). Does nothing when the data root is blank or relative.
    /// Idempotent: a second call adds no second source.
    /// </summary>
    public static IConfigurationBuilder AddKekHostConfig(this IConfigurationBuilder builder)
    {
        var dataRoot = builder.Build()[$"{BazaarHostOptions.SectionName}:DataRoot"];
        if (string.IsNullOrWhiteSpace(dataRoot) || !Path.IsPathFullyQualified(dataRoot))
        {
            return builder;
        }

        InsertBelowEnvironment(builder, KekFilePath(dataRoot));
        InsertBelowEnvironment(builder, WagFilePath(dataRoot));
        InsertBelowEnvironment(builder, CodingFilePath(dataRoot));
        InsertBelowEnvironment(builder, IntakeFilePath(dataRoot));
        InsertBelowEnvironment(builder, VaultFilePath(dataRoot));
        return InsertBelowEnvironment(builder, CustodyFilePath(dataRoot));
    }

    /// <summary>The optional WAG settings file for <paramref name="dataRoot"/> (<c>Bazaar:Wag:*</c>), written only by the optional WAG setup step (doc 97). Absent unless that step ran.</summary>
    public static string WagFilePath(string dataRoot) => Path.Combine(dataRoot, "config", "wag.json");

    /// <summary>The optional coding harness settings file (<c>Coding:Harness:Enabled</c>, <c>Repo</c>, <c>Git:AppNoreplyEmail</c>), written only by the optional coding setup step (doc 45 section 1.15a). Absent unless that step ran.</summary>
    public static string CodingFilePath(string dataRoot) => Path.Combine(dataRoot, "config", "coding.json");

    /// <summary>The optional intake settings file (<c>Bazaar:Intake:ProjectId</c> and <c>VaultId</c>, and the grant routes switch), written only by the optional team setup step (doc 45 section 1.15a). Absent unless that step ran.</summary>
    public static string IntakeFilePath(string dataRoot) => Path.Combine(dataRoot, "config", "intake.json");
    /// <summary>The default Vault file (<c>Memory:Vault:*</c>, <c>Constellation:VaultId</c>), written by the default Vault setup step (doc 45 step 13a, PROPOSED). Absent when the operator brings their own Vault.</summary>
    public static string VaultFilePath(string dataRoot) => Path.Combine(dataRoot, "config", "vault.json");

    /// <summary>The bootstrap key reference file for <paramref name="dataRoot"/>, written by the setup custody step (<c>Bazaar:Host:KekReference</c>).</summary>
    public static string CustodyFilePath(string dataRoot) => Path.Combine(dataRoot, "config", "custody.json");

    /// <summary>
    /// Reads <c>Bazaar:Host:BootRoot</c> from what the builder already holds and inserts the volume settings file
    /// (<c>config/volume.json</c> on the boot root, doc 63 section 10) before the first environment-variable source. The
    /// volume bootstrap writes it with the data root, the install id, the volume id and the instance class. Does nothing
    /// when the boot root is blank or relative. Idempotent. Call it before <see cref="AddKekHostConfig"/>, which needs the
    /// data root this file may supply.
    /// </summary>
    public static IConfigurationBuilder AddVolumeHostConfig(this IConfigurationBuilder builder)
    {
        var bootRoot = builder.Build()[DataVolumeOptions.BootRootKey];
        if (string.IsNullOrWhiteSpace(bootRoot) || !Path.IsPathFullyQualified(bootRoot))
        {
            return builder;
        }

        return InsertBelowEnvironment(builder, VolumeHostConfigFile.PathFor(bootRoot));
    }

    private static IConfigurationBuilder InsertBelowEnvironment(IConfigurationBuilder builder, string path)
    {
        if (builder.Sources.OfType<JsonConfigurationSource>().Any(s => IsFile(s, path)))
        {
            return builder;
        }

        var source = new JsonConfigurationSource { Path = path, Optional = true, ReloadOnChange = false };
        source.ResolveFileProvider();

        var at = builder.Sources.ToList().FindIndex(s => s is EnvironmentVariablesConfigurationSource);
        if (at < 0)
        {
            builder.Sources.Add(source);
        }
        else
        {
            builder.Sources.Insert(at, source);
        }

        return builder;
    }

    // Building a source splits an absolute path into a provider root and a file name, so compare the joined form.
    private static bool IsFile(JsonConfigurationSource source, string path)
    {
        var joined = source.FileProvider is PhysicalFileProvider physical && source.Path is not null
            ? Path.Combine(physical.Root, source.Path)
            : source.Path;
        return string.Equals(joined, path, StringComparison.Ordinal);
    }
}
