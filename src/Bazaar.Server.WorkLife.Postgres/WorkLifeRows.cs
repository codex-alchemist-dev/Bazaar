using Bazaar.Server.WorkLife.Scheduler.Abstractions;

namespace Bazaar.Server.WorkLife.Postgres;

/// <summary>Converts between the stored columns and the schedule and state types the calculator and the scheduler use.</summary>
internal static class WorkLifeRows
{
    /// <summary>Builds the schedule and optional break policy from an <c>agent_schedule</c> row. Throws <see cref="FormatException"/> or <see cref="ArgumentException"/> for a row that cannot be read.</summary>
    public static (AgentSchedule Schedule, BreakPolicy? Breaks) ReadSchedule(string tz, string shiftsJson, string? curfewJson, string? breaksJson)
    {
        var schedule = new AgentSchedule(tz, ScheduleJsonCodec.ParseShifts(shiftsJson), ScheduleJsonCodec.ParseCurfew(curfewJson));
        var breaks = ScheduleJsonCodec.ParseBreaks(breaksJson) is { } b ? new BreakPolicy(b.Window, b.Length) : null;
        return (schedule, breaks);
    }

    public static string StateToText(AvailabilityMachineState state) => state switch
    {
        AvailabilityMachineState.OnShift => "on_shift",
        AvailabilityMachineState.Draining => "draining",
        AvailabilityMachineState.Break => "break",
        AvailabilityMachineState.Off => "off",
        AvailabilityMachineState.Vacation => "vacation",
        _ => throw new ArgumentOutOfRangeException(nameof(state), state, "Unknown availability state."),
    };

    public static AvailabilityMachineState StateFromText(string text) => text switch
    {
        "on_shift" => AvailabilityMachineState.OnShift,
        "draining" => AvailabilityMachineState.Draining,
        "break" => AvailabilityMachineState.Break,
        "off" => AvailabilityMachineState.Off,
        "vacation" => AvailabilityMachineState.Vacation,
        _ => throw new InvalidOperationException($"'{text}' is not an availability state."),
    };
}
