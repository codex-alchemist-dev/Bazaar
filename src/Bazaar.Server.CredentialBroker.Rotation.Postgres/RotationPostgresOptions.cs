using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.CredentialBroker.Rotation.Postgres;

/// <summary>
/// The operator settings of the host seams (section <c>Bazaar:CredentialBroker:Rotation</c>, doc 48 section 10). Everything is off by default, so
/// a host that sets nothing offers no rotation class (fail closed):
/// <list type="bullet">
/// <item><c>secret-scope-key:CandidateKekProvider</c>: the KEK provider kind (<c>file</c>, <c>dpapi</c>, <c>tpm</c>) a rotation moves the scope keys to. Blank (the default)
/// rotates within the host's own kind, to its next generation, when that kind holds generations (doc 14, "Versioned KEK ids"). The kind of the active KEK means the same.</item>
/// <item><c>github-app-key:TestInstallationId</c> and <c>github-app-key:TestRepository</c>: the installation and bare repository the test call mints a token for. Both are needed; blank or 0 is off.</item>
/// <item><c>github-app-key:TestPermissions:&lt;name&gt;</c>: the test token's permissions (name to level). Default <c>metadata</c> = <c>read</c>, the narrowest.</item>
/// </list>
/// </summary>
internal sealed record RotationPostgresOptions(
    string? CandidateKekProvider,
    long TestInstallationId,
    string? TestRepository,
    IReadOnlyDictionary<string, string> TestPermissions)
{
    internal const string Section = "Bazaar:CredentialBroker:Rotation";

    /// <summary>True when the GitHub App class has its test installation and repository.</summary>
    public bool GitHubAppConfigured => TestInstallationId > 0 && !string.IsNullOrWhiteSpace(TestRepository);

    /// <summary>Reads the settings. A malformed value fails the start rather than being ignored.</summary>
    public static RotationPostgresOptions From(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var scope = configuration.GetSection(Section + ":secret-scope-key");
        var app = configuration.GetSection(Section + ":github-app-key");

        var kind = scope["CandidateKekProvider"]?.Trim().ToLowerInvariant();
        if (!string.IsNullOrEmpty(kind) && !HostScopeKekOpener.IsSupportedKind(kind))
        {
            throw new InvalidOperationException($"{Section}:secret-scope-key:CandidateKekProvider '{kind}' must be one of: file, dpapi, tpm (or blank for off).");
        }

        long installation = 0;
        var installationText = app["TestInstallationId"];
        if (!string.IsNullOrWhiteSpace(installationText)
            && (!long.TryParse(installationText, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out installation) || installation < 0))
        {
            throw new InvalidOperationException($"{Section}:github-app-key:TestInstallationId must be a whole number.");
        }

        var permissions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var child in app.GetSection("TestPermissions").GetChildren())
        {
            if (!string.IsNullOrWhiteSpace(child.Value))
            {
                permissions[child.Key] = child.Value.Trim();
            }
        }

        if (permissions.Count == 0)
        {
            permissions["metadata"] = "read";
        }

        return new RotationPostgresOptions(string.IsNullOrEmpty(kind) ? null : kind, installation, app["TestRepository"]?.Trim(), permissions);
    }
}
