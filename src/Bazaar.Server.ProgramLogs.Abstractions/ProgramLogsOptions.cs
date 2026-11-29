using Cdax.Annales;

namespace Bazaar.Server.ProgramLogs.Abstractions;

/// <summary>
/// Operator-set program log settings (doc 81 section 6.11, PROPOSED defaults). The root is the directory that holds
/// the <c>global/</c> and <c>module/</c> trees. Retention windows are in days and cannot go below the library floor.
/// </summary>
public sealed record ProgramLogsOptions(
    string RootPath,
    ProgramLogLevel GlobalMinimum = ProgramLogLevel.Information,
    int DefaultRetentionDays = 30,
    int TraceRetentionDays = 3);
