namespace Bazaar.Server.Components.Backup.Http;

/// <summary>Operator settings of the restore routes. The defaults are the safe ones: no inbox means no restore.</summary>
public sealed class RestoreRouteOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:Backup:Restore";

    /// <summary>
    /// The directory restore bundles are placed in by the operator. A client names a file in it and nothing else. When null or empty,
    /// every route answers 503 <c>restore_unavailable</c>.
    /// </summary>
    public string? InboxDirectory { get; set; }

    /// <summary>How long a failed or finished restore stays readable through the status route.</summary>
    public TimeSpan FinishedRetention { get; set; } = TimeSpan.FromHours(1);

    /// <summary>The most restores the registry remembers; the oldest finished one goes first.</summary>
    public int MaxEntries { get; set; } = 16;
}
