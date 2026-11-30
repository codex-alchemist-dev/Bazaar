using System.Text.RegularExpressions;

namespace Bazaar.Architecture.Tests;

/// <summary>
/// One passkey verifier (doc 32 section 4, issue #1757). The hand-written <c>Bazaar.Server.SignIn.WebAuthn</c> module is the only real
/// <c>IPasskeyAssertionVerifier</c>; the sign-in module's deny-all default and the development stand-in are the only other
/// implementations. Passkey credentials have one port (<c>Cdax.Identity.Passkeys.IPasskeyCredentialStore</c>, in Module.Identity), so no
/// Bazaar project declares a second store interface. The <c>Fido2</c> library is not used (it pulls the native NSec library).
/// There is no baseline: zero offenders is the rule.
/// </summary>
public class PasskeyVerifierTests
{
    /// <summary>The only classes allowed to implement <c>IPasskeyAssertionVerifier</c>: the real verifier, the fail-closed default and the development stand-in.</summary>
    internal static readonly string[] AllowedVerifierImplementations =
    [
        "WebAuthnAssertionVerifier",
        "DenyAllPasskeyVerifier",
        "DevPasskeyAssertionVerifier",
    ];

    private static readonly Regex _verifierImplementer = new(@"\bclass\s+(\w+)[^{;]*?:[^{;]*\bIPasskeyAssertionVerifier\b", RegexOptions.Compiled);

    private static readonly Regex _secondStoreInterface = new(@"\binterface\s+IPasskeyCredentialStore\b", RegexOptions.Compiled);

    private static IEnumerable<string> SourceFiles() =>
        Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"));

    private static IEnumerable<string> ProjectFiles() =>
        Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "src"), "*.csproj", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(RepoPaths.Root, "tests"), "*.csproj", SearchOption.AllDirectories))
            .Where(f => !f.Split(Path.DirectorySeparatorChar).Any(s => s is "bin" or "obj"));

    /// <summary>Classes whose declaration names <c>IPasskeyAssertionVerifier</c> as a base, as "Class" names, in order.</summary>
    internal static IReadOnlyList<string> VerifierImplementations(IEnumerable<string> sourceTexts) =>
        sourceTexts.SelectMany(t => _verifierImplementer.Matches(t).Select(m => m.Groups[1].Value)).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray();

    /// <summary>Every "interface IPasskeyCredentialStore" declaration among the given source texts, as a count.</summary>
    internal static int SecondStoreInterfaces(IEnumerable<string> sourceTexts) => sourceTexts.Sum(t => _secondStoreInterface.Count(t));

    /// <summary>Project names that are the removed Passkeys module (<c>Bazaar.Server.SignIn.Passkeys</c> and its children).</summary>
    internal static bool IsPasskeysModuleProject(string projectName) => projectName.StartsWith("Bazaar.Server.SignIn.Passkeys", StringComparison.Ordinal);

    /// <summary>True for a package reference to the <c>Fido2</c> library or any of its packages (<c>Fido2NetLib</c>, ...).</summary>
    internal static bool IsFido2Package(string package) => package.StartsWith("Fido2", StringComparison.OrdinalIgnoreCase);

    [Fact]
    public void Only_the_allowlisted_classes_implement_the_passkey_verifier_and_the_webauthn_one_does()
    {
        var found = VerifierImplementations(SourceFiles().Select(File.ReadAllText)).ToArray();

        Assert.Empty(found.Except(AllowedVerifierImplementations, StringComparer.Ordinal));
        Assert.Contains("WebAuthnAssertionVerifier", found);
    }

    [Fact]
    public void No_passkey_sign_in_project_named_passkeys_exists()
    {
        var names = ProjectFiles().Select(f => Path.GetFileNameWithoutExtension(f)).Where(IsPasskeysModuleProject).ToArray();
        var slnx = File.ReadAllText(Path.Combine(RepoPaths.Root, "Bazaar.slnx"));

        Assert.Empty(names);
        Assert.DoesNotContain("SignIn.Passkeys", slnx, StringComparison.Ordinal);
    }

    [Fact]
    public void No_project_references_the_fido2_package()
    {
        var offenders = ProjectFiles()
            .SelectMany(f => System.Xml.Linq.XDocument.Load(f).Descendants("PackageReference")
                .Select(e => (Project: Path.GetFileNameWithoutExtension(f), Package: e.Attribute("Include")?.Value ?? string.Empty)))
            .Where(p => IsFido2Package(p.Package))
            .Select(p => $"{p.Project} -> {p.Package}")
            .ToArray();

        Assert.Empty(offenders);
    }

    [Fact]
    public void There_is_one_passkey_credential_store_interface()
    {
        var count = SecondStoreInterfaces(SourceFiles().Select(File.ReadAllText));

        Assert.Equal(0, count);
    }

    /// <summary>Seeded self-check: a planted second verifier, a Passkeys project, a Fido2 reference and a second store interface are all flagged.</summary>
    [Fact]
    public void Seeded_violations_are_flagged()
    {
        var planted = """
            public sealed class RogueVerifier : IPasskeyAssertionVerifier { }
            public sealed class WebAuthnAssertionVerifier(WebAuthnOptions o) : IPasskeyAssertionVerifier { }
            public sealed class DevPasskeyAssertionVerifier(IOptions<DevAuthOptions> options, Func<string> token) : IPasskeyAssertionVerifier { }
            """;
        Assert.Equal(["DevPasskeyAssertionVerifier", "RogueVerifier", "WebAuthnAssertionVerifier"], VerifierImplementations([planted]));
        Assert.Equal(1, SecondStoreInterfaces(["public interface IPasskeyCredentialStore { }", "public class X { }"]));
        Assert.Equal(0, SecondStoreInterfaces(["public class Y : IPasskeyCredentialStore { }"]));
        Assert.True(IsPasskeysModuleProject("Bazaar.Server.SignIn.Passkeys.Postgres"));
        Assert.False(IsPasskeysModuleProject("Bazaar.Server.SignIn.WebAuthn"));
        Assert.True(IsFido2Package("Fido2NetLib"));
        Assert.True(IsFido2Package("Fido2"));
        Assert.False(IsFido2Package("Npgsql"));
    }
}
