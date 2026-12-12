using Microsoft.Extensions.Logging;

namespace Bazaar.Server.Setup.Team;

/// <summary>Log lines of the team step. A step result that is a success but hires nobody is written nowhere an operator reads, so the log says why (doc 45 section 1.15a).</summary>
internal static partial class TeamSetupLog
{
    [LoggerMessage(EventId = 1, Level = LogLevel.Warning, Message = "team.roster hired nobody: the gateway lists no Claude source (enable Bazaar:Gateway:ClaudeLane with a source). Apply again once it has one.")]
    public static partial void NoClaudeSource(ILogger logger);

    [LoggerMessage(EventId = 2, Level = LogLevel.Warning, Message = "team.roster cannot hire: missing port(s) {Missing}.")]
    public static partial void MissingPorts(ILogger logger, string missing);
}
