using Bazaar.Server.Community.Actions;

namespace Bazaar.Server.Community.Observatory;

/// <summary>Options for <c>NpgsqlCommunityLogReader.ListAsync</c>. <see cref="Limit"/> is clamped to 1 to 200.</summary>
public sealed record CommunityLogFilter
{
    /// <summary>Smallest page size.</summary>
    public const int MinLimit = 1;

    /// <summary>Largest page size.</summary>
    public const int MaxLimit = 200;

    /// <summary>Page size used when the caller gives none.</summary>
    public const int DefaultLimit = 50;

    /// <summary>Creates a filter. A null <paramref name="AgentId"/> or <paramref name="Platform"/> matches all values.</summary>
    /// <param name="AgentId">Only rows for this agent, or null for all agents.</param>
    /// <param name="Platform">Only rows for this platform, or null for all platforms.</param>
    /// <param name="Limit">Page size. Values outside 1 to 200 are clamped.</param>
    /// <param name="After">Position of the last row of the previous page, or null for the first page.</param>
    public CommunityLogFilter(string? AgentId = null, string? Platform = null, int Limit = DefaultLimit, CommunityLogPosition? After = null)
    {
        this.AgentId = AgentId;
        this.Platform = Platform;
        this.Limit = Math.Clamp(Limit, MinLimit, MaxLimit);
        this.After = After;
    }

    /// <summary>Only rows strictly older than this position in (created_at, id) order, or null for the newest rows.</summary>
    public CommunityLogPosition? After { get; }

    /// <summary>Only rows for this agent, or null for all agents.</summary>
    public string? AgentId { get; }

    /// <summary>Only rows for this platform, or null for all platforms.</summary>
    public string? Platform { get; }

    /// <summary>Page size, always between <see cref="MinLimit"/> and <see cref="MaxLimit"/>.</summary>
    public int Limit { get; }
}

/// <summary>Projects <see cref="CommunityActionRecord"/> rows into <see cref="CommunityLogRow"/>. The body is dropped here.</summary>
public static class CommunityLog
{
    /// <summary>Maps one action record to a log row. <see cref="CommunityActionRecord.Body"/> is never copied.</summary>
    /// <param name="record">Record as read from <c>community_action</c>.</param>
    /// <returns>The log row, with the body hash as lowercase hex.</returns>
    public static CommunityLogRow Project(CommunityActionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new CommunityLogRow(
            record.Id,
            record.AgentId,
            record.Platform,
            record.Action,
            record.TargetUrl,
            ToHexOrNull(record.BodySha256),
            record.Status,
            record.CreatedAt,
            record.ApprovalId,
            record.ExternalId);
    }

    /// <summary>Lowercase hex of a hash, or null when there is none.</summary>
    internal static string? ToHexOrNull(byte[]? hash) => hash is null ? null : Convert.ToHexStringLower(hash);
}

/// <summary>One page of the community log and the position to continue from.</summary>
/// <param name="Rows">Rows of the page, newest first.</param>
/// <param name="Next">Position of the last row when older rows exist, else null.</param>
public sealed record CommunityLogPage(IReadOnlyList<CommunityLogRow> Rows, CommunityLogPosition? Next);

/// <summary>Reads pages of the community log. The seam the HTTP route depends on.</summary>
public interface ICommunityLogReader
{
    /// <summary>Returns one page of log rows, newest first, with keyset continuation.</summary>
    Task<CommunityLogPage> ListPageAsync(CommunityLogFilter filter, CancellationToken ct = default);
}
