using System.Xml.Linq;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// Enforces the backup provider split (docs/design/33-backup-dr-and-export.md, "Provider modules [PROPOSED]"; DECISIONS-LOG round 39).
/// The backup component is provider-neutral: it holds the seams (IBackupTargetProvider, the engine and target resolution) and no
/// provider SDK. Restic, pg_basebackup and the directory target are separate provider modules that reference the component, and the
/// host composes them. The component never references a provider, and providers never reference each other.
/// </summary>
public class BackupProviderSplitTests
{
    private const string _neutral = "Bazaar.Server.Components.Backup";
    private static readonly string[] _providers = ["Bazaar.Server.Components.Backup.Restic", "Bazaar.Server.Components.Backup.PgBasebackup", "Bazaar.Server.Components.Backup.DirectoryTarget"];

    /// <summary>Provider SDK packages the neutral backup component must never reference.</summary>
    private static readonly string[] _providerSdkPackages = ["Npgsql"];

    /// <summary>Provider implementation types that must not appear in the neutral backup component.</summary>
    private static readonly string[] _providerTypeNames = ["ResticBackupTarget", "ResticBackupTargetProvider", "PgBasebackupEngine", "DirectoryBackupTarget", "NpgsqlDataSource"];

    [Fact]
    public void Backup_component_references_no_provider_module()
    {
        var refs = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(_neutral)).ToArray();

        Assert.Empty(refs.Intersect(_providers, StringComparer.Ordinal));
    }

    [Fact]
    public void Backup_component_references_no_provider_sdk()
    {
        var packages = XDocument.Load(RepoPaths.ProjectFile(_neutral)).Descendants("PackageReference")
            .Select(e => e.Attribute("Include")?.Value ?? string.Empty);

        Assert.Empty(packages.Intersect(_providerSdkPackages, StringComparer.OrdinalIgnoreCase));
    }

    [Fact]
    public void Each_provider_depends_on_the_component_and_not_on_a_sibling()
    {
        foreach (var provider in _providers)
        {
            var refs = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(provider)).ToArray();

            Assert.Contains(_neutral, refs);
            Assert.Empty(refs.Intersect(_providers.Where(p => p != provider), StringComparer.Ordinal));
        }
    }

    [Fact]
    public void Host_composes_every_backup_provider()
    {
        var refs = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile("Bazaar.Server.Host")).ToArray();

        Assert.Empty(_providers.Except(refs, StringComparer.Ordinal));
    }

    [Fact]
    public void Backup_component_source_names_no_provider_implementation()
    {
        var findings = ArchitectureRules.SourceFiles([RepoPaths.SourceDirectory(_neutral)])
            .Where(f => _providerTypeNames.Any(t => f.Text.Contains(t, StringComparison.Ordinal)))
            .Select(f => f.Path)
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.True(findings.Length == 0, "Provider implementation named in the neutral backup component:\n" + string.Join('\n', findings));
    }
}
