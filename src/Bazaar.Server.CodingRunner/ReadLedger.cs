using System.Collections.Concurrent;

namespace Bazaar.Server.CodingRunner;

/// <summary>
/// Remembers which file contents an agent has read in a worktree (doc 17, Tool ergonomics: prior-read rule). The <c>read</c> tool
/// records the SHA-256 of what it loaded; a whole-file overwrite of an existing file is allowed only when the file still holds those
/// bytes. The ledger is in memory and bounded: on overflow it forgets everything, which only makes the model read again (fails closed).
/// </summary>
public sealed class ReadLedger
{
    /// <summary>Most remembered files before the ledger forgets everything.</summary>
    public const int MaxEntries = 4096;

    private readonly ConcurrentDictionary<(string Agent, string Worktree, string Path), string> _reads = new();

    /// <summary>Notes that the agent has seen the file at <paramref name="path"/> holding <paramref name="sha256"/>.</summary>
    public void Record(string agentId, string worktreeKey, string path, string sha256)
    {
        if (_reads.Count >= MaxEntries)
        {
            _reads.Clear();
        }

        _reads[(agentId, worktreeKey, path)] = sha256;
    }

    /// <summary>True when the agent's last read or write of the file saw exactly <paramref name="sha256"/>.</summary>
    public bool HasSeen(string agentId, string worktreeKey, string path, string sha256) =>
        _reads.TryGetValue((agentId, worktreeKey, path), out var seen) && string.Equals(seen, sha256, StringComparison.Ordinal);
}
