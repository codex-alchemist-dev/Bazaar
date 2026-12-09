using Bazaar.Server.CodingRunner;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.Coding.GuestHost;

/// <summary>
/// The operator's <c>run_checks</c> configuration (doc 17, "Shell and run_checks handlers": the commands are host-configured, never the
/// agent's). Section <c>Coding:Harness:Checks</c>: <c>Commands:&lt;n&gt;:Tool</c>, <c>Kind</c> (<c>Build</c>, <c>Test</c> or <c>Other</c>), <c>Argv:&lt;n&gt;</c>,
/// <c>Cwd</c> (relative to the worktree, default <c>.</c>) and <c>TimeoutSeconds</c>; plus <c>GitTimeoutSeconds</c> (default 60),
/// <c>MaxChangedFiles</c> (default 200) and <c>MaxFileBytes</c> (default 262144). With no command configured there is nothing to run, so
/// <c>run_checks</c> answers <c>checks_unavailable</c> (an unset install never reports a pass).
/// </summary>
public sealed record GuestCheckOptions(
    IReadOnlyList<CheckCommand> Commands,
    TimeSpan GitTimeout,
    int MaxChangedFiles,
    int MaxFileBytes)
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Coding:Harness:Checks";

    /// <summary>Reads the section. A malformed entry throws, naming its key, so a host start stops on a typo instead of running other checks.</summary>
    public static GuestCheckOptions From(IConfiguration? configuration)
    {
        var section = configuration?.GetSection(SectionName);
        var commands = new List<CheckCommand>();
        foreach (var entry in section?.GetSection("Commands").GetChildren() ?? [])
        {
            var key = $"{SectionName}:Commands:{entry.Key}";
            var tool = entry["Tool"];
            if (string.IsNullOrWhiteSpace(tool))
            {
                throw new InvalidOperationException($"{key}:Tool is required.");
            }

            if (!Enum.TryParse<CheckToolKind>(entry["Kind"], ignoreCase: true, out var kind) || !Enum.IsDefined(kind))
            {
                throw new InvalidOperationException($"{key}:Kind must be Build, Test or Other.");
            }

            var argv = entry.GetSection("Argv").GetChildren().Select(c => c.Value).ToList();
            if (argv.Count == 0 || argv.Any(a => string.IsNullOrEmpty(a)))
            {
                throw new InvalidOperationException($"{key}:Argv needs at least one non-empty element.");
            }

            TimeSpan? timeout = null;
            if (entry["TimeoutSeconds"] is { Length: > 0 } seconds)
            {
                timeout = int.TryParse(seconds, out var s) && s > 0 ? TimeSpan.FromSeconds(s) : throw new InvalidOperationException($"{key}:TimeoutSeconds must be a positive whole number.");
            }

            commands.Add(new CheckCommand(tool.Trim(), kind, argv!, string.IsNullOrWhiteSpace(entry["Cwd"]) ? "." : entry["Cwd"]!, timeout));
        }

        return new GuestCheckOptions(
            commands,
            TimeSpan.FromSeconds(Positive(section?["GitTimeoutSeconds"], 60, "GitTimeoutSeconds")),
            Positive(section?["MaxChangedFiles"], 200, "MaxChangedFiles"),
            Positive(section?["MaxFileBytes"], 262_144, "MaxFileBytes"));
    }

    private static int Positive(string? value, int fallback, string name) =>
        string.IsNullOrWhiteSpace(value) ? fallback
            : int.TryParse(value, out var n) && n > 0 ? n
            : throw new InvalidOperationException($"{SectionName}:{name} must be a positive whole number.");
}
