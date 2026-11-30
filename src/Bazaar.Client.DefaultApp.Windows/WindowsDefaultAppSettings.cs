using System.Text.RegularExpressions;

namespace Bazaar.Client.DefaultApp.Windows;

/// <summary>
/// Settings for per-user default-app registration on Windows (doc 28, "OS integration"). Everything is written under HKCU, so no
/// administrator rights are needed. The values are configurable [PROPOSED] defaults: doc 45 names the <c>bazaar://</c> scheme.
/// </summary>
public sealed partial record WindowsDefaultAppSettings
{
    /// <summary>Absolute path of the installed client executable, used in the shell command and the icon.</summary>
    public required string ExecPath { get; init; }

    /// <summary>The ProgID that holds the handler. Written under <c>Software\Classes</c>.</summary>
    public string ProgId { get; init; } = "Bazaar.Url";

    /// <summary>Name shown in Settings and in the registered applications list.</summary>
    public string DisplayName { get; init; } = "Bazaar";

    /// <summary>The URL scheme the handler claims, without the colon.</summary>
    public string UrlScheme { get; init; } = "bazaar";

    /// <summary>The capabilities key, relative to HKCU, that <c>RegisteredApplications</c> points at.</summary>
    public string CapabilitiesKey { get; init; } = @"Software\Bazaar\Capabilities";

    /// <summary>Schemes the handler may never claim, because Windows or the browser owns them.</summary>
    public static readonly IReadOnlyList<string> ReservedSchemes = ["http", "https", "file", "mailto", "ms-settings", "javascript", "shell"];

    /// <summary>Checks every value and fails closed on anything that could break the registry command or claim a reserved scheme.</summary>
    /// <exception cref="ArgumentException">A value is unsafe or malformed.</exception>
    public void Validate()
    {
        if (string.IsNullOrEmpty(ExecPath) || !AbsolutePath().IsMatch(ExecPath))
        {
            throw new ArgumentException("ExecPath must be an absolute Windows path such as C:\\... or \\\\server\\share\\...", nameof(ExecPath));
        }

        if (ExecPath.Any(c => c is '"' || char.IsControl(c)))
        {
            throw new ArgumentException("ExecPath must not contain quotes or control characters.", nameof(ExecPath));
        }

        if (ProgId is null || !ProgIdPattern().IsMatch(ProgId))
        {
            throw new ArgumentException("ProgId must be letters, digits and dots, starting with a letter.", nameof(ProgId));
        }

        if (string.IsNullOrWhiteSpace(DisplayName) || DisplayName.Any(c => char.IsControl(c) || c == '"'))
        {
            throw new ArgumentException("DisplayName must be text without quotes or control characters.", nameof(DisplayName));
        }

        if (UrlScheme is null || !SchemePattern().IsMatch(UrlScheme) || ReservedSchemes.Contains(UrlScheme, StringComparer.Ordinal))
        {
            throw new ArgumentException("UrlScheme must be a lowercase scheme name that is not reserved.", nameof(UrlScheme));
        }

        if (CapabilitiesKey is null
            || !CapabilitiesKey.StartsWith(@"Software\", StringComparison.OrdinalIgnoreCase)
            || CapabilitiesKey.Contains(@"\Classes\", StringComparison.OrdinalIgnoreCase)
            || CapabilitiesKey.Contains("UserChoice", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(@"CapabilitiesKey must be a key under Software, outside Classes, and never UserChoice.", nameof(CapabilitiesKey));
        }
    }

    [GeneratedRegex(@"^([A-Za-z]:\\|\\\\)[^<>|*?]+$", RegexOptions.CultureInvariant)]
    private static partial Regex AbsolutePath();

    [GeneratedRegex(@"^[A-Za-z][A-Za-z0-9.]*$", RegexOptions.CultureInvariant)]
    private static partial Regex ProgIdPattern();

    [GeneratedRegex(@"^[a-z][a-z0-9+.-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex SchemePattern();
}
