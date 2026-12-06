using Cdax.Annales;

namespace Bazaar.Server.ProgramLogs.Abstractions;

/// <summary>
/// Operator-set program log settings (doc 81 section 6.11, PROPOSED defaults). The root is the directory that holds
/// the <c>global/</c> and <c>module/</c> trees. Retention windows are in days and cannot go below the library floor.
/// <c>QueueCapacity</c> bounds the queue between <c>ILogger</c> calls and the file writer; a full queue drops the new entry and counts it.
/// <c>ReservedForErrors</c> is extra room used only by Warning-and-above entries and entries with an exception (doc 81 section 6.5, <c>logs.queue.reserved_for_errors</c>).
/// </summary>
public sealed record ProgramLogsOptions(
    string RootPath,
    ProgramLogLevel GlobalMinimum = ProgramLogLevel.Information,
    int DefaultRetentionDays = 30,
    int TraceRetentionDays = 3,
    int QueueCapacity = 4096,
    int ReservedForErrors = 1024);
