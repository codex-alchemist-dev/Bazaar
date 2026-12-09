using Cdax.Settings;

namespace Bazaar.Server.Setup.Coding;

/// <summary>
/// The install-time coding harness keys of the setup step (doc 45 section 1.15a, PROPOSED). They exist only while this module is
/// installed, so a build without it has no <c>coding.*</c> setup key and the wizard is unchanged.
/// </summary>
public static class CodingSetupSettings
{
    /// <summary>Setting name of the switch.</summary>
    public const string EnabledName = CodingSetupContract.EnabledName;

    /// <summary>Setting name of the default repository id.</summary>
    public const string RepoName = CodingSetupContract.RepoName;

    /// <summary>Setting name of the GitHub App noreply address.</summary>
    public const string NoreplyEmailName = CodingSetupContract.NoreplyEmailName;

    /// <summary>Turns the coding harness on (<c>Coding:Harness:Enabled</c>). Off by default.</summary>
    public static readonly SettingKey<bool> Enabled = new(
        "coding.enabled", false, SettingScope.Install, SettingRole.Operator,
        "Turns on the coding harness at the next host start. Off by default. It is active only when every harness port is bound; the admin health row coding-harness says which are not.");

    /// <summary>The default repository (<c>Coding:Harness:Repo</c>). Required when enabled.</summary>
    public static readonly SettingKey<string> Repo = new(
        "coding.repo", string.Empty, SettingScope.Install, SettingRole.Operator,
        "The id of the repository the coding harness works on by default. Required when coding.enabled is true.",
        validate: value => value.Length <= 200 && value.All(c => !char.IsControl(c)) ? null : "must be at most 200 characters with no control characters.");

    /// <summary>The GitHub App noreply address written as the commit author email (<c>Coding:Harness:Git:AppNoreplyEmail</c>).</summary>
    public static readonly SettingKey<string> NoreplyEmail = new(
        "coding.git_noreply_email", string.Empty, SettingScope.Install, SettingRole.Operator,
        "The GitHub App's noreply address, used as the agent commit author email. Required when coding.enabled is true; no domain is built in.",
        validate: value => value.Length == 0 || CodingHostConfig.IsPlausibleEmail(value) ? null : "must be empty or an email address.");

    /// <summary>Every key of the step.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [Enabled, Repo, NoreplyEmail];
}

/// <summary>This module's contribution to the settings registry (doc 03).</summary>
public sealed class CodingSetupSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => CodingSetupSettings.All;
}
