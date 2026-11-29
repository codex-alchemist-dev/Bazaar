namespace Bazaar.Accessibility;

/// <summary>What a live region announces (doc 49 section 2).</summary>
public enum AnnouncementCategory
{
    /// <summary>A new message in the open group chat.</summary>
    GroupMessage,

    /// <summary>A mention of the viewer.</summary>
    Mention,

    /// <summary>An approval request that waits for the viewer.</summary>
    ApprovalRequest,

    /// <summary>A Kodo incident.</summary>
    KodoIncident,

    /// <summary>A sheet or dialog opened or closed by the viewer's own action. Never rate-limited: it answers a keypress.</summary>
    Dialog,
}
