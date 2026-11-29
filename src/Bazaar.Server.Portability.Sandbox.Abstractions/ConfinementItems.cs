namespace Bazaar.Server.Portability.Sandbox;

/// <summary>
/// Names of the confinement items a provider reports as applied or not applied (doc 44 section 8.3). The neutral fallback
/// reports them without any OS provider, so the names live in the contract rather than in a provider.
/// </summary>
public static class ConfinementItems
{
    public const string NoNetwork = "no-network";
    public const string CpuLimit = "cpu-limit";
    public const string NoFileWrites = "no-file-writes";
    public const string NoCoreDumps = "no-core-dumps";
    public const string GroupKill = "process-group-kill";
    public const string NoChildProcesses = "no-child-processes";
    public const string FileReadScope = "file-read-scope";
    public const string ProcessTreeKill = "process-tree-kill";
}
