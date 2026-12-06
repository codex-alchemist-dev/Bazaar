namespace Bazaar.Kodo.Sentinel;

/// <summary>
/// What the sentinel process is (doc 46 section 5.2). The sentinel is a separate process, not a component inside the server host, so
/// it has no <c>ComponentManifest</c>; this is its manifest. It states the process id, its role, and the one rule that keeps it small
/// enough to review in one sitting: it shares code with Kodo through the verifier only.
/// </summary>
public static class SentinelManifest
{
    /// <summary>The process id, as in doc 46 section 5.2.</summary>
    public const string Id = "kodo-sentinel";

    /// <summary>The executable's name, as in doc 46 section 5.2.</summary>
    public const string ProcessName = "Bazaar.Kodo.Sentinel";

    /// <summary>The Kodo library namespaces the sentinel may use: the verifier, the slot switcher and its seams, and the runtime layout.</summary>
    public static IReadOnlyList<string> SharedKodoNamespaces { get; } = ["Cdax.Kodo.Runtime", "Cdax.Kodo.Sentinel"];

    /// <summary>What only the sentinel may do (doc 46 section 2): restart Kodo or the server host, and switch an immutable slot.</summary>
    public static IReadOnlyList<string> Responsibilities { get; } =
    [
        "verify the active slot and its pointer before Kodo starts",
        "start Kodo from the verified slot and restart it with backoff",
        "stop restarting Kodo on a crash loop and say so in the status file",
        "promote a candidate slot, run its probation window, and roll back on failure",
        "write kodo.sentinel.status.json, the only thing it serves",
    ];
}
