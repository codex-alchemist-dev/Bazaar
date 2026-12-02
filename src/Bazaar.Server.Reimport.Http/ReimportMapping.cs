using Bazaar.Contracts.Reimport;

namespace Bazaar.Server.Reimport.Http;

/// <summary>Maps the module's session and conflict records to the wire records and parses the wire names back (doc 76 section 6.3).</summary>
internal static class ReimportMapping
{
    internal static ReimportSessionDto ToDto(ReimportSession s) => new(
        s.SessionId,
        "Re-import " + s.SourceSha256[..Math.Min(8, s.SourceSha256.Length)],
        StateName(s.State),
        s.FieldsApplied,
        s.ConflictsTotal,
        s.ConflictsOpen,
        s.ExpiresAt);

    internal static ReimportSessionViewDto ToView(ReimportSession s) => new(ToDto(s), [.. s.Conflicts.Select(ToDto)]);

    internal static ReimportConflictDto ToDto(ReimportConflict c) => new(
        c.ConflictId, c.TargetKind, c.TargetId, c.Field, c.Base, c.Ours, c.Theirs, c.GroupKey,
        c.State switch
        {
            ConflictState.Open => "open",
            ConflictState.Resolved => "resolved",
            _ => "stale",
        },
        c.Choice is { } choice ? ChoiceName(choice) : null,
        c.ManualValue);

    internal static string StateName(ReimportSessionState state) => state switch
    {
        ReimportSessionState.Scanning => "scanning",
        ReimportSessionState.Diffed => "diffed",
        ReimportSessionState.AwaitingReview => "awaiting_review",
        ReimportSessionState.Committing => "committing",
        ReimportSessionState.Complete => "complete",
        ReimportSessionState.Abandoned => "abandoned",
        _ => "failed",
    };

    internal static string ChoiceName(ConflictChoice choice) => choice switch
    {
        ConflictChoice.TakeTheirs => "take_theirs",
        ConflictChoice.KeepOurs => "keep_ours",
        _ => "manual_value",
    };

    internal static bool TryParseChoice(string? name, out ConflictChoice choice)
    {
        switch (name)
        {
            case "take_theirs":
                choice = ConflictChoice.TakeTheirs;
                return true;
            case "keep_ours":
                choice = ConflictChoice.KeepOurs;
                return true;
            case "manual_value":
                choice = ConflictChoice.ManualValue;
                return true;
            default:
                choice = default;
                return false;
        }
    }
}
