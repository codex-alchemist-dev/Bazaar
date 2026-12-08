namespace Bazaar.Kodo.Sentinel;

/// <summary>
/// The sentinel's configuration (doc 46 sections 5.3, 6.1 and 7.8), read from the <c>Bazaar:Kodo:Sentinel</c> section. Every value has a
/// safe default except the two directories and the trust root, which an install must supply: a sentinel with no pinned key trusts nothing.
/// </summary>
public sealed class SentinelOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:Kodo:Sentinel";

    /// <summary>The runtime root (<c>kodo-runtime</c>): <c>slot-a</c>, <c>slot-b</c> and the pointer files.</summary>
    public string RuntimeRoot { get; set; } = "";

    /// <summary>The data directory (<c>kodo-data</c>). The status file and the sentinel journal go here, never in the runtime root.</summary>
    public string DataRoot { get; set; } = "";

    /// <summary>The JSON file that pins the install trust root (doc 46 section 6.1). See <see cref="TrustRootLoader"/> for its shape.</summary>
    public string TrustedKeysFile { get; set; } = "";

    /// <summary>The Kodo executable, relative to a slot directory.</summary>
    public string KodoEntryPoint { get; set; } = "kodo";

    /// <summary>The probation window in minutes (<c>kodo.integrity.probation_min</c>, default 10).</summary>
    public int ProbationMinutes { get; set; } = 10;

    /// <summary>Restarts that make a crash loop (doc 46 section 7.1: 5 starts in 10 minutes).</summary>
    public int CrashLoopStarts { get; set; } = 5;

    /// <summary>The window of the crash-loop rule, in minutes.</summary>
    public int CrashLoopWindowMinutes { get; set; } = 10;

    /// <summary>
    /// The loopback port that serves the status file (doc 46 sections 5.2 and 7.8), or 0 for none (the default). The listener binds
    /// 127.0.0.1 only and answers GET /status; there is no other route and no way to bind another address.
    /// </summary>
    public int LoopbackPort { get; set; }

    /// <summary>
    /// Whether a slot switch hands the database instance lock over from the old slot to the candidate (doc 46 section 6.3, PROPOSED option B,
    /// default true). Off, the candidate is started beside the old slot and refuses at the lock, so a switch cannot pass probation.
    /// </summary>
    public bool HandoffEnabled { get; set; } = true;

    /// <summary>How long the old slot has to stop and release the lock, in seconds (default 30, floor 5, ceiling 300). Also the candidate's wait for it.</summary>
    public int HandoffTimeoutSeconds { get; set; } = 30;

    /// <summary>Why these options cannot run the sentinel, or null when they can.</summary>
    public string? Validate()
    {
        if (string.IsNullOrWhiteSpace(RuntimeRoot))
        {
            return $"{SectionName}:RuntimeRoot is not set.";
        }

        if (string.IsNullOrWhiteSpace(DataRoot))
        {
            return $"{SectionName}:DataRoot is not set.";
        }

        if (string.Equals(Path.GetFullPath(RuntimeRoot), Path.GetFullPath(DataRoot), StringComparison.OrdinalIgnoreCase))
        {
            return "The data directory must not be the runtime root: the runtime is read-only and data is not (doc 46 section 6.2).";
        }

        if (string.IsNullOrWhiteSpace(TrustedKeysFile))
        {
            return $"{SectionName}:TrustedKeysFile is not set, so nothing could be trusted.";
        }

        if (string.IsNullOrWhiteSpace(KodoEntryPoint) || Path.IsPathRooted(KodoEntryPoint) || KodoEntryPoint.Contains("..", StringComparison.Ordinal))
        {
            return "KodoEntryPoint must be a relative path inside the slot.";
        }

        if (ProbationMinutes < 1 || CrashLoopStarts < 2 || CrashLoopWindowMinutes < 1)
        {
            return "ProbationMinutes and CrashLoopWindowMinutes must be at least 1, and CrashLoopStarts at least 2.";
        }

        if (LoopbackPort is < 0 or > 65535)
        {
            return "LoopbackPort must be 0 (off) or a port from 1 to 65535.";
        }

        if (HandoffTimeoutSeconds is < 5 or > 300)
        {
            return "HandoffTimeoutSeconds must be from 5 to 300.";
        }

        return null;
    }
}
