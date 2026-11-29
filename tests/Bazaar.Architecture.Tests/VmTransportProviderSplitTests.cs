using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// The guest transport split (audit P2 item 8, doc 16 WP7). The provider-neutral VmTransport project and its Abstractions hold no Hyper-V or vsock
/// code, reference no provider module and compile no shared socket source. Each provider is its own module with a component manifest.
/// </summary>
public class VmTransportProviderSplitTests
{
    private const string _neutral = "Bazaar.Server.VmTransport";
    private const string _neutralAbstractions = "Bazaar.Server.VmTransport.Abstractions";
    private const string _hyperVSocket = "Bazaar.Server.VmTransport.HyperVSocket";
    private const string _vsock = "Bazaar.Server.VmTransport.Vsock";

    private static readonly string[] _providers = [_hyperVSocket, _vsock];

    /// <summary>A class or interface whose base list names ICdaxModule.</summary>
    private static readonly Regex _moduleClass = new(@"\bclass\s+\w+\s*:[^{]*\bICdaxModule\b", RegexOptions.CultureInvariant);

    /// <summary>The static manifest every module class declares.</summary>
    private static readonly Regex _manifestDefinition = new(@"public\s+static\s+ComponentManifest\s+ManifestDefinition\b", RegexOptions.CultureInvariant);

    /// <summary>A Hyper-V or vsock type declared by name.</summary>
    private static readonly Regex _providerTypeDeclaration = new(@"\b(class|struct|record|interface|enum)\s+(HvSocket|Vsock)\w*", RegexOptions.CultureInvariant);

    [Fact]
    public void Neutral_projects_reference_no_provider_module()
    {
        foreach (var project in new[] { _neutral, _neutralAbstractions })
        {
            var references = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(project)).ToList();

            Assert.DoesNotContain(references, n => n.EndsWith(".HyperVSocket", StringComparison.Ordinal) || n.EndsWith(".Vsock", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Neutral_projects_compile_no_shared_socket_source()
    {
        foreach (var project in new[] { _neutral, _neutralAbstractions })
        {
            var compiled = XDocument.Load(RepoPaths.ProjectFile(project))
                .Descendants("Compile")
                .SelectMany(e => new[] { e.Attribute("Include")?.Value, e.Attribute("Link")?.Value })
                .Where(v => v is not null)
                .Select(v => v!.Replace('\\', '/'))
                .Where(v => v.Contains("Shared/VmSockets", StringComparison.OrdinalIgnoreCase))
                .ToList();

            Assert.Empty(compiled);
        }
    }

    [Fact]
    public void Each_provider_is_a_project_with_a_module_class_and_a_static_manifest()
    {
        foreach (var provider in _providers)
        {
            Assert.True(File.Exists(RepoPaths.ProjectFile(provider)), $"{provider} has no project file.");

            var sources = ArchitectureRules.SourceFiles([RepoPaths.SourceDirectory(provider)]).ToList();

            Assert.Contains(sources, s => _moduleClass.IsMatch(s.Text));
            Assert.Contains(sources, s => _manifestDefinition.IsMatch(s.Text));
        }
    }

    [Fact]
    public void Neutral_sources_name_no_service_guid_and_declare_no_provider_type()
    {
        var findings = new List<string>();
        foreach (var (path, text) in ArchitectureRules.SourceFiles([RepoPaths.SourceDirectory(_neutral)]))
        {
            var lines = text.Split('\n');
            for (var i = 0; i < lines.Length; i++)
            {
                if (lines[i].Contains("service_guid", StringComparison.Ordinal) || _providerTypeDeclaration.IsMatch(lines[i]))
                {
                    findings.Add($"{path}:{i + 1}: {lines[i].Trim()}");
                }
            }
        }

        Assert.Empty(findings);
    }
}
