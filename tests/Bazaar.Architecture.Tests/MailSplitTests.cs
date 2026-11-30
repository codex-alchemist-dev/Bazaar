using System.Xml.Linq;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// The mail split (doc 22, "Components" and "Back ends"; the neutral-plus-provider rule of DECISIONS-LOG round 39). The neutral
/// mail core and its Abstractions reference no MIME or SMTP library. Only the MimeKit and MailKit providers may reference MimeKit
/// or MailKit. Each back end is its own provider project, references only neutral contracts, and is composed by the host.
/// This test has no pending list: a new mail library reference fails at once.
/// </summary>
public class MailSplitTests
{
    private const string _neutralMail = "Bazaar.Server.Mail";
    private const string _neutralMailAbstractions = "Bazaar.Server.Mail.Abstractions";
    private const string _core = "Bazaar.Server";
    private const string _host = "Bazaar.Server.Host";

    private static readonly string[] _mailLibraryProviders = ["Bazaar.Server.Mail.MimeKit", "Bazaar.Server.Mail.Generic"];
    private static readonly string[] _mailProviders = ["Bazaar.Server.Mail.MimeKit", "Bazaar.Server.Mail.Generic", "Bazaar.Server.Mail.Cloudflare", "Bazaar.Server.Mail.ScamBait"];
    private static readonly string[] _mailLibraries = ["MimeKit", "MailKit"];

    [Fact]
    public void Only_the_mime_and_mail_kit_providers_reference_MimeKit_or_MailKit()
    {
        var referencing = SourceProjectsReferencingMailLibraries().ToHashSet(StringComparer.Ordinal);

        var unexpected = referencing.Except(_mailLibraryProviders).ToArray();
        Assert.True(unexpected.Length == 0, "MimeKit and MailKit must stay in the mail providers. New references: " + string.Join(", ", unexpected));
    }

    [Fact]
    public void Neutral_mail_and_its_abstractions_reference_no_mail_library()
    {
        foreach (var project in new[] { _neutralMail, _neutralMailAbstractions })
        {
            var packages = PackageNames(RepoPaths.ProjectFile(project)).ToArray();
            Assert.All(_mailLibraries, library => Assert.DoesNotContain(library, packages));
        }
    }

    [Fact]
    public void Each_mail_provider_references_only_neutral_contracts_and_kernel()
    {
        foreach (var provider in _mailProviders)
        {
            var references = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(provider)).ToArray();
            Assert.All(references, name => Assert.True(
                ModuleNeutralityTests.IsNeutralReference(name),
                $"{provider} may reference only neutral contracts and Cdax kernel projects, found {name}."));
        }
    }

    [Fact]
    public void Quarantine_never_depends_on_the_optional_scam_baiting_module()
    {
        // Scam mail is quarantined whether or not the optional protocol is on (doc 22, doc 45 section 1.11), so the quarantine path
        // must not be able to consult the protocol: neither the mail core nor its abstractions reference the ScamBait module.
        foreach (var project in new[] { _neutralMail, _neutralMailAbstractions })
        {
            Assert.DoesNotContain("Bazaar.Server.Mail.ScamBait", ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(project)));
        }
    }

    [Fact]
    public void Core_references_no_mail_provider_and_no_neutral_mail_implementation()
    {
        var references = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(_core)).ToArray();
        Assert.DoesNotContain(_neutralMail, references);
        Assert.Empty(references.Intersect(_mailProviders));
    }

    [Fact]
    public void Host_composes_every_mail_provider()
    {
        var references = ArchitectureRules.ProjectReferenceNames(RepoPaths.ProjectFile(_host)).ToArray();
        Assert.Empty(_mailProviders.Except(references));
    }

    private static IEnumerable<string> PackageNames(string csproj) =>
        XDocument.Load(csproj).Descendants("PackageReference")
            .Select(e => e.Attribute("Include")?.Value ?? string.Empty)
            .Where(n => n.Length > 0);

    private static IEnumerable<string> SourceProjectsReferencingMailLibraries()
    {
        var src = Path.Combine(RepoPaths.Root, "src");
        foreach (var csproj in Directory.EnumerateFiles(src, "*.csproj", SearchOption.AllDirectories))
        {
            if (csproj.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || csproj.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            {
                continue;
            }

            if (PackageNames(csproj).Any(name => _mailLibraries.Contains(name, StringComparer.Ordinal)))
            {
                yield return Path.GetFileNameWithoutExtension(csproj);
            }
        }
    }
}
