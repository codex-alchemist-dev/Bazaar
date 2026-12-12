using System.Globalization;

namespace Bazaar.Server.Dashboard.WorkLoop;

/// <summary>A "last time" figure. <see cref="At"/> null means it never happened; a null <see cref="WorkLoopLast"/> means its module is not installed.</summary>
public sealed record WorkLoopLast(DateTimeOffset? At);

/// <summary>The figures the "Work loop" section shows. A null figure means the module behind it is not installed, and the item is left out.</summary>
public sealed record WorkLoopFigures
{
    public long? OnShift { get; init; }

    public long? WrappingUp { get; init; }

    public long? OnBreak { get; init; }

    public long? OffShift { get; init; }

    public long? OnVacation { get; init; }

    public long? CalledIn { get; init; }

    public long? StalledBeingRevived { get; init; }

    public long? ResumeWakesSince { get; init; }

    public long? HandedBackSince { get; init; }

    public long? PlanningRoundsSince { get; init; }

    public WorkLoopLast? LastPlanningRound { get; init; }

    public long? HandoverNotesSince { get; init; }

    public WorkLoopLast? LastHandoverNote { get; init; }
}

/// <summary>Reads <see cref="WorkLoopFigures"/> for the window starting at <paramref name="since"/>. The Postgres provider implements it.</summary>
public interface IWorkLoopReader
{
    Task<WorkLoopFigures> ReadAsync(DateTimeOffset since, CancellationToken ct);
}

/// <summary>
/// Section "Work loop" (id <see cref="Id"/>), for any signed-in caller: whether the persistent team loop (docs 09, 12, 38) is running.
/// Counts and times only; never a card title, trigger purpose or message body (doc 27 offline rule). Cards per column and loop-guard
/// trips are in "Agents and Kanban" and not repeated here.
/// </summary>
public sealed class WorkLoopSource(IWorkLoopReader? reader = null, TimeProvider? time = null) : IDashboardSectionSource
{
    /// <summary>The section id (doc 02).</summary>
    public const string Id = "work_loop";

    public const string Title = "Work loop";

    /// <summary>The text of a "last" figure that never happened.</summary>
    public const string Never = "never";

    /// <summary>The window used when the client sends no <c>since</c>.</summary>
    public static readonly TimeSpan DefaultWindow = TimeSpan.FromHours(24);

    public string SectionId => Id;

    public async Task<DashboardSectionResult?> ReadAsync(DashboardViewer viewer, DateTimeOffset? since, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(viewer);
        if (reader is null)
        {
            return null;
        }

        var from = since ?? (time ?? TimeProvider.System).GetUtcNow() - DefaultWindow;
        var f = await reader.ReadAsync(from, ct).ConfigureAwait(false);
        var items = new List<DashboardItem>();
        Add(items, "On shift", f.OnShift);
        Add(items, "Wrapping up", f.WrappingUp);
        Add(items, "On break", f.OnBreak);
        Add(items, "Off shift", f.OffShift);
        Add(items, "On vacation", f.OnVacation);
        Add(items, "Called in", f.CalledIn);
        Add(items, "Stalled cards being revived", f.StalledBeingRevived);
        Add(items, "Resume wakes since last seen", f.ResumeWakesSince);
        Add(items, "Handed back to Ready since last seen", f.HandedBackSince);
        Add(items, "Planning rounds since last seen", f.PlanningRoundsSince);
        Add(items, "Last planning round", f.LastPlanningRound);
        Add(items, "Handover notes since last seen", f.HandoverNotesSince);
        Add(items, "Last handover note", f.LastHandoverNote);
        return items.Count == 0 ? null : new DashboardSectionResult(Title, items);
    }

    /// <summary>Formats a time as the dashboard shows it, for example <c>2026-12-12 19:20 UTC</c>.</summary>
    public static string FormatTime(DateTimeOffset at) =>
        at.ToUniversalTime().ToString("yyyy-MM-dd HH:mm 'UTC'", CultureInfo.InvariantCulture);

    private static void Add(List<DashboardItem> items, string label, long? value)
    {
        if (value is { } n)
        {
            items.Add(new DashboardItem(label, n.ToString(CultureInfo.InvariantCulture)));
        }
    }

    private static void Add(List<DashboardItem> items, string label, WorkLoopLast? last)
    {
        if (last is not null)
        {
            items.Add(new DashboardItem(label, last.At is { } at ? FormatTime(at) : Never));
        }
    }
}
