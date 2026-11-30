namespace Bazaar.Server.Verification;

/// <summary>
/// Settings for the server-run verification of pull requests (doc 17 Verification, doc 34 Verification gate). Bound from
/// <c>Bazaar:Verification</c>. The shipped defaults are the safe ones: nothing runs unconfined and nothing runs until a runner is supplied.
/// </summary>
public sealed class VerificationOptions
{
    /// <summary>The configuration section name.</summary>
    public const string SectionName = "Bazaar:Verification";

    /// <summary>Folder where each run makes its fresh clone. Empty means a folder under the system temp path. It is deleted after the run.</summary>
    public string WorkRoot { get; set; } = string.Empty;

    /// <summary>The program that builds the clone (doc 34: <c>build.sh</c> in a fresh clone, warnings as errors). On Windows hosts configure <c>pwsh</c>.</summary>
    public string BuildExecutable { get; set; } = "bash";

    /// <summary>Arguments for <see cref="BuildExecutable"/>.</summary>
    public IList<string> BuildArguments { get; set; } = ["build.sh"];

    /// <summary>Longest a clean build may take before it counts as an error.</summary>
    public TimeSpan BuildTimeout { get; set; } = TimeSpan.FromMinutes(45);

    /// <summary>
    /// True registers <see cref="ProcessRunner"/>, which runs git and the build directly on the host with no confinement. Off by default:
    /// with no <see cref="IProcessRunner"/> registered, a pull request is recorded as an error and nothing runs (fail closed).
    /// </summary>
    public bool AllowUnconfinedRunner { get; set; }

    /// <summary>False stops the GitHub trigger from verifying anything. On by default.</summary>
    public bool Enabled { get; set; } = true;
}
