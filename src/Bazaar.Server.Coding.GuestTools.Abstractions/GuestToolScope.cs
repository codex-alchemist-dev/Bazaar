namespace Bazaar.Server.Coding.GuestTools;

/// <summary>
/// Which tools the in-VM <c>bazaar</c> command may reach (doc 17 "In-VM bazaar command", Scope; mechanics PROPOSED): the coordination tools
/// (GC, board, memory, Council, skills) and the working-context tools only. Coding tools (<c>shell</c>, <c>run_checks</c>, push) are never
/// reachable from inside the VM, so a command cannot start another command or push around the push gate.
/// </summary>
public static class GuestToolScope
{
    /// <summary>The audit kind of a call made through the command, and its origin name in docs (<c>vm_command</c>).</summary>
    public const string AuditKind = "tool.vm_command";

    /// <summary>Name prefixes of the reachable tools.</summary>
    public static IReadOnlyList<string> Prefixes { get; } = ["gc.", "kanban.", "memory.", "memory_", "council.", "skills.", "context."];

    /// <summary>True when <paramref name="tool"/> may be called from inside the VM (it still needs the running turn's allowlist and policy).</summary>
    public static bool IsReachable(string? tool) =>
        !string.IsNullOrEmpty(tool) && Prefixes.Any(p => tool.StartsWith(p, StringComparison.Ordinal) && tool.Length > p.Length);
}
