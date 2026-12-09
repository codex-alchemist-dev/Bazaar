namespace Bazaar.Server.Setup.Coding;

/// <summary>
/// The names other modules and tools may rely on for the coding harness setup step (doc 45 section 1.15a, PROPOSED): the step id,
/// the plan setting names, the configuration keys the step projects, and the admin health row. Values only, no behaviour.
/// </summary>
public static class CodingSetupContract
{
    /// <summary>The setup step id and audit step name.</summary>
    public const string StepId = "coding.harness";

    /// <summary>Plan setting: turns the harness on.</summary>
    public const string EnabledName = "coding.enabled";

    /// <summary>Plan setting: the default repository id.</summary>
    public const string RepoName = "coding.repo";

    /// <summary>Plan setting: the GitHub App noreply address.</summary>
    public const string NoreplyEmailName = "coding.git_noreply_email";

    /// <summary>Plan setting: the default <c>run_checks</c> profile, <c>dotnet</c> (default) or <c>none</c>.</summary>
    public const string ChecksName = "coding.checks";

    /// <summary>The profile that configures dotnet build, test and format.</summary>
    public const string DotnetChecks = "dotnet";

    /// <summary>The profile that configures no command.</summary>
    public const string NoChecks = "none";

    /// <summary>Configuration key the step projects for the switch.</summary>
    public const string EnabledConfigKey = "Coding:Harness:Enabled";

    /// <summary>Configuration key the step projects for the repository.</summary>
    public const string RepoConfigKey = "Coding:Harness:Repo";

    /// <summary>Configuration key the step projects for the address.</summary>
    public const string NoreplyEmailConfigKey = "Coding:Harness:Git:AppNoreplyEmail";

    /// <summary>The admin health row of the setup half. The host's own row for the ports is <c>coding-harness</c>.</summary>
    public const string HealthCheckName = "coding-setup";
}
