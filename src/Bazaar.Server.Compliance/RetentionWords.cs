using System.Globalization;
using Bazaar.Server.Retention;

namespace Bazaar.Server.Compliance;

/// <summary>Plain-words form of a retention row, shared by the access report and the generated reports.</summary>
internal static class RetentionWords
{
    public const string Kept = "kept";
    public const string NoRow = "kept (no retention row)";

    public static string Describe(RetentionCategory? row)
    {
        if (row is null)
            return NoRow;
        if (row.Period is not { } period)
            return Kept;
        var days = (long)Math.Ceiling(period.TotalDays);
        return string.Create(CultureInfo.InvariantCulture, $"{days} days, then {row.Method}; soft-delete window {(long)Math.Ceiling(row.SoftDeleteWindow.TotalDays)} days");
    }
}
