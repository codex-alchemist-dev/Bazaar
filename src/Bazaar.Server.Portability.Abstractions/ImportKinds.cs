namespace Bazaar.Server.Portability;

/// <summary>Record kinds that the importers set and the commit path routes (doc 44 section 8.1 and 8.2).</summary>
public static class ImportKinds
{
    /// <summary>Records with this kind become GC entries. Every other kind becomes a Vault file.</summary>
    public const string GcEntry = "chat-entry";

    /// <summary>Records with this kind become Kanban tasks (doc 44 section 8.2). Set by the Trello mapping.</summary>
    public const string KanbanTask = "kanban-task";
}

/// <summary>Maps a record to the target kind it lands in. Pure, so importer modules can use it without the commit path.</summary>
public static class ImportTargetRouting
{
    public static ImportTargetKind TargetFor(SourceRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        if (string.Equals(record.Kind, ImportKinds.GcEntry, StringComparison.Ordinal)) return ImportTargetKind.GcMessage;
        if (string.Equals(record.Kind, ImportKinds.KanbanTask, StringComparison.Ordinal)) return ImportTargetKind.KanbanTask;
        return ImportTargetKind.VaultFile;
    }
}
