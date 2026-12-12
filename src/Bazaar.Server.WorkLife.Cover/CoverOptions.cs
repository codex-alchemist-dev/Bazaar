namespace Bazaar.Server.WorkLife.Cover;

/// <summary>
/// Operator configuration under <c>Bazaar:WorkLife:CoverMentions</c> (docs/design/09, "Cover takes mentions in the open" [PROPOSED]). Off
/// until <see cref="Enabled"/> is true, so a fresh install behaves as before.
/// </summary>
public sealed class CoverOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:WorkLife:CoverMentions";

    /// <summary>Whether the pass runs. Default false.</summary>
    public bool Enabled { get; set; }

    /// <summary>Time between passes.</summary>
    public TimeSpan PassInterval { get; set; } = TimeSpan.FromSeconds(20);

    /// <summary>How long a mention waits with nobody to cover before a notice is posted in its GC (<c>schedule.cover_notice_hours</c>).</summary>
    public TimeSpan NoticeAfter { get; set; } = TimeSpan.FromHours(4);

    /// <summary>The documented spelling (doc 09): whole hours, <c>Bazaar:WorkLife:CoverMentions:NoticeHours</c>. When set it wins over <see cref="NoticeAfter"/>.</summary>
    public int? NoticeHours { get; set; }

    /// <summary>The wait that applies: <see cref="NoticeHours"/> when set, else <see cref="NoticeAfter"/>.</summary>
    public TimeSpan EffectiveNotice => NoticeHours is { } hours ? TimeSpan.FromHours(hours) : NoticeAfter;

    /// <summary>Most mentions one pass hands on.</summary>
    public int MaxItemsPerPass { get; set; } = 5;

    /// <summary>Most mentions one cover is handed in any hour.</summary>
    public int MaxItemsPerCoverPerHour { get; set; } = 6;

    /// <summary>The inbox holder name the handed-on items are completed under.</summary>
    public string Holder { get; set; } = "work-life-cover";

    /// <summary>Checks the values. Throws <see cref="ArgumentException"/> for one that cannot work.</summary>
    public void Validate()
    {
        if (PassInterval <= TimeSpan.Zero)
        {
            throw new ArgumentException("PassInterval must be positive.", nameof(PassInterval));
        }

        if (EffectiveNotice < TimeSpan.Zero || MaxItemsPerPass < 1 || MaxItemsPerCoverPerHour < 1 || string.IsNullOrWhiteSpace(Holder))
        {
            throw new ArgumentException("NoticeAfter must not be negative, the caps must be at least 1 and Holder must be set.");
        }
    }
}
