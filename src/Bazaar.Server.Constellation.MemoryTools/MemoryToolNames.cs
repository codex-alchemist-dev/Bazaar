namespace Bazaar.Server.Constellation.MemoryTools;

/// <summary>The exact names agents call the memory tools by (docs/design/08-memory-system.md section 2).</summary>
public static class MemoryToolNames
{
    public const string Store = "memory_store";
    public const string Retrieve = "memory_retrieve";
    public const string Update = "memory_update";
    public const string Deprecate = "memory_deprecate";
}
