using Cdax.Settings;

namespace Bazaar.Server.CredentialBroker.Wag.Setup;

/// <summary>
/// The install-time WAG keys of the setup wizard step (doc 97 "Setup wizard step", PROPOSED). They exist only while the Wag setup module is
/// installed, so a build without it has no <c>wag.*</c> key and the wizard is unchanged. <c>IncludeNickname</c>, <c>IncludeRoles</c> and
/// <c>PublishMetadata</c> are deliberately not offered at install: the first two are per-AS grant opt-ins and the third is paste-only by default.
/// </summary>
public static class WagSetupSettings
{
    /// <summary>The setting names, as literals the settings doc check can read.</summary>
    public const string EnabledName = "wag.enabled";

    /// <summary>Setting name of the issuer URL.</summary>
    public const string IssuerName = "wag.issuer";

    /// <summary>Setting name of the assertion lifetime.</summary>
    public const string AssertionSecondsName = "wag.assertion_seconds";

    /// <summary>Setting name of the per-audience cap.</summary>
    public const string MaxAssertionsPerMinuteName = "wag.max_assertions_per_minute";

    /// <summary>Setting name of the operator's confirmation to create the <c>wag</c> signing key.</summary>
    public const string CreateSigningKeyName = "wag.create_signing_key";

    /// <summary>Turns the module on (<c>Bazaar:Wag:Enabled</c>). Off by default.</summary>
    public static readonly SettingKey<bool> Enabled = new(
        "wag.enabled", false, SettingScope.Install, SettingRole.Operator,
        "Turns on the optional Workload Authorization Grant issuer. Off by default; nothing is signed until it is on and an issuer is set.");

    /// <summary>The <c>iss</c> claim (<c>Bazaar:Wag:Issuer</c>). Empty means none.</summary>
    public static readonly SettingKey<string> Issuer = new(
        "wag.issuer", string.Empty, SettingScope.Install, SettingRole.Operator,
        "The issuer URL of WAG assertions: https, no query, fragment or user info. Pasted into each authorization server by hand; nothing is published.",
        validate: value => value.Length == 0 || WagOptions.IsValidIssuer(value) ? null : "must be empty or an https URL with no query, fragment or user info.");

    /// <summary>Assertion lifetime (<c>Bazaar:Wag:AssertionSeconds</c>).</summary>
    public static readonly SettingKey<int> AssertionSeconds = new(
        "wag.assertion_seconds", 60, SettingScope.Install, SettingRole.Operator,
        "Lifetime of one WAG assertion in seconds, 1 to 300. Above the ceiling is refused, not clamped.",
        validate: value => value is >= WagOptions.MinAssertionSeconds and <= WagOptions.MaxAssertionSeconds ? null : "must be between 1 and 300.");

    /// <summary>Per-audience assertion cap (<c>Bazaar:Wag:MaxAssertionsPerMinute</c>).</summary>
    public static readonly SettingKey<int> MaxAssertionsPerMinute = new(
        "wag.max_assertions_per_minute", 30, SettingScope.Install, SettingRole.Operator,
        "Assertions per authorization server per minute, 1 to 600.",
        validate: value => value is >= WagOptions.MinAssertionsPerMinute and <= WagOptions.MaxAssertionsPerMinuteCeiling ? null : "must be between 1 and 600.");

    /// <summary>The operator's confirmation that the setup step may create the <c>wag</c> signing key when none exists.</summary>
    public static readonly SettingKey<bool> CreateSigningKey = new(
        "wag.create_signing_key", false, SettingScope.Install, SettingRole.Operator,
        "Confirms that setup may create the wag signing key when none exists. Without it setup never creates a key and shows no JWKS until one exists.");

    /// <summary>Every key of the step.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [Enabled, Issuer, AssertionSeconds, MaxAssertionsPerMinute, CreateSigningKey];
}

/// <summary>The Wag setup module's contribution to the settings registry (doc 03).</summary>
public sealed class WagSetupSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => WagSetupSettings.All;
}
