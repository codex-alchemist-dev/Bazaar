using Bazaar.Server.Retention;

namespace Bazaar.Server.Compliance;

/// <summary>
/// Builds the access report of doc 48 section 12 from the data inventory (doc 32 section 9), the retention table and the processor
/// registry. Only entries that can hold personal data are listed. Category, store and field names only. Sources that are not composed are named
/// in <see cref="AccessReport.MissingSources"/>.
/// </summary>
public sealed class AccessReportBuilder(
    IDataInventory? inventory = null,
    IRetentionPolicy? retention = null,
    IProcessorRegistry? processors = null,
    TimeProvider? time = null) : IAccessReportBuilder
{
    /// <summary>Missing-source id: the data inventory.</summary>
    public const string InventorySource = "data-inventory";

    /// <summary>Missing-source id: the retention table.</summary>
    public const string RetentionSource = "retention-table";

    /// <summary>Missing-source id: the processor registry. It is listed when not composed or when it lists no processors.</summary>
    public const string ProcessorSource = "processor-registry";

    private readonly TimeProvider _time = time ?? TimeProvider.System;

    /// <inheritdoc />
    public AccessReport Build()
    {
        var missing = new List<string>();
        var categories = new List<AccessCategory>();
        if (inventory is null)
        {
            missing.Add(InventorySource);
        }
        else
        {
            if (retention is null)
                missing.Add(RetentionSource);

            foreach (var group in inventory.Entries.Where(e => e.ContainsPersonalData).GroupBy(e => e.Category, StringComparer.Ordinal).OrderBy(g => g.Key, StringComparer.Ordinal))
            {
                categories.Add(new AccessCategory(
                    group.Key,
                    [.. group.Select(e => e.Store)],
                    [.. group.SelectMany(e => e.Fields.Count == 0 ? [e.Store + ".*"] : e.Fields.Select(f => e.Store + "." + f))],
                    [.. group.Select(e => e.Purpose)],
                    retention is null ? "unknown (retention table not composed)" : RetentionWords.Describe(retention.Find(group.Key))));
            }
        }

        var recipients = processors?.Processors ?? [];
        var recipientsConfigured = processors is { IsConfigured: true };
        if (!recipientsConfigured)
            missing.Add(ProcessorSource);

        return new AccessReport(_time.GetUtcNow(), categories, recipients, recipientsConfigured, missing, AccessReportScopeNotes.Embedded);
    }
}
