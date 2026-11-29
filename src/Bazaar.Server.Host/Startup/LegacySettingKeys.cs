namespace Bazaar.Server.Host.Startup;

/// <summary>
/// Maps the crash-report setting keys this install stored before the rename (<c>telemetry.crash.*</c>) onto the keys
/// the code reads now. A new key that is already stored always wins, so an operator's later choice is never overwritten
/// by an old value. The library names no product, so the host carries this table.
/// </summary>
internal static class LegacySettingKeys
{
    /// <summary>Old key to new key. Generic keys moved to <c>cdax.telemetry.*</c>; diagnosis keys to <c>bazaar.diagnosis.*</c>.</summary>
    public static IReadOnlyDictionary<string, string> Map { get; } = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["telemetry.crash.mode"] = "cdax.telemetry.mode",
        ["telemetry.crash.screenshot"] = "cdax.telemetry.screenshot",
        ["telemetry.crash.redaction_extra_patterns"] = "cdax.telemetry.redaction_extra_patterns",
        ["telemetry.crash.log_lines"] = "cdax.telemetry.log_lines",
        ["telemetry.crash.retention_days"] = "cdax.telemetry.retention_days",
        ["telemetry.crash.screenshot_retention_days"] = "cdax.telemetry.screenshot_retention_days",
        ["telemetry.crash.local_queue_days"] = "cdax.telemetry.local_queue_days",
        ["telemetry.crash.issue_repo"] = "cdax.telemetry.issue_repo",
        ["telemetry.crash.issues_per_day"] = "cdax.telemetry.issues_per_day",
        ["telemetry.crash.diagnosis"] = "bazaar.diagnosis.mode",
        ["telemetry.crash.diagnosis_model"] = "bazaar.diagnosis.model",
        ["telemetry.crash.issue_diagnosis_post"] = "bazaar.diagnosis.issue_post",
        ["telemetry.crash.npu_diagnosis"] = "bazaar.diagnosis.npu",
    };

    /// <summary>
    /// Reads <paramref name="key"/> from <paramref name="store"/>. A new key that is stored wins. Otherwise the old key
    /// that maps to it is read, so a value stored before the rename still applies.
    /// </summary>
    public static string? Read(IReadOnlyDictionary<string, string> store, string key)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrEmpty(key);

        if (store.TryGetValue(key, out var value))
        {
            return value;
        }

        foreach (var (legacy, current) in Map)
        {
            if (current == key && store.TryGetValue(legacy, out var legacyValue))
            {
                return legacyValue;
            }
        }

        return null;
    }
}
