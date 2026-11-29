namespace Bazaar.Server.OfflineSync.Rules;

/// <summary>A stored Kanban field: its value and its version. An absent field has a null value and version 0.</summary>
/// <param name="Value">The field value, or null when the field was never set.</param>
/// <param name="Version">The field version.</param>
public readonly record struct KanbanFieldSnapshot(string? Value, long Version);
