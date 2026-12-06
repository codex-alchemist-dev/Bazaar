namespace Bazaar.Server.Mail.BuiltIn.Identity;

/// <summary>
/// Tuning for mailbox app credentials (configuration section <see cref="SectionName"/>). Every value has a safe shipped default, and a
/// value that is zero or negative falls back to it, so a bad setting never loosens a limit. The login lockout is a rate limit, not a
/// permanent block: it ends when the window does.
/// </summary>
public sealed class MailboxCredentialOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:Mail:BuiltIn:Credentials";

    /// <summary>The most active credentials one mailbox may hold at once.</summary>
    public int MaxActivePerMailbox { get; set; } = 10;

    /// <summary>Failed logins against one mailbox inside <see cref="FailureWindow"/> before that mailbox refuses every login until the window passes.</summary>
    public int MailboxFailureLimit { get; set; } = 20;

    /// <summary>Failed logins from one client address inside <see cref="FailureWindow"/> before that address is refused.</summary>
    public int AddressFailureLimit { get; set; } = 10;

    /// <summary>The sliding window both failure limits count in.</summary>
    public TimeSpan FailureWindow { get; set; } = TimeSpan.FromMinutes(15);

    /// <summary>How long a new credential lives when the issuer names no lifetime. Null (the default) means it does not expire.</summary>
    public TimeSpan? DefaultLifetime { get; set; }

    /// <summary>The longest label, in characters.</summary>
    public int MaxLabelLength { get; set; } = 64;

    /// <summary>Reads the section's values, ignoring any that is missing or malformed (the default stays). No reflection, so it is trim and AOT safe.</summary>
    internal static MailboxCredentialOptions From(Microsoft.Extensions.Configuration.IConfiguration? configuration)
    {
        var options = new MailboxCredentialOptions();
        var section = configuration?.GetSection(SectionName);
        if (section is null)
        {
            return options;
        }

        options.MaxActivePerMailbox = ReadInt(section[nameof(MaxActivePerMailbox)], options.MaxActivePerMailbox);
        options.MailboxFailureLimit = ReadInt(section[nameof(MailboxFailureLimit)], options.MailboxFailureLimit);
        options.AddressFailureLimit = ReadInt(section[nameof(AddressFailureLimit)], options.AddressFailureLimit);
        options.MaxLabelLength = ReadInt(section[nameof(MaxLabelLength)], options.MaxLabelLength);
        options.FailureWindow = ReadSpan(section[nameof(FailureWindow)]) ?? options.FailureWindow;
        options.DefaultLifetime = ReadSpan(section[nameof(DefaultLifetime)]) ?? options.DefaultLifetime;
        return options;
    }

    private static int ReadInt(string? text, int fallback) =>
        int.TryParse(text, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : fallback;

    private static TimeSpan? ReadSpan(string? text) =>
        TimeSpan.TryParse(text, System.Globalization.CultureInfo.InvariantCulture, out var value) ? value : null;

    internal int ActiveCap => MaxActivePerMailbox > 0 ? MaxActivePerMailbox : 10;

    internal int MailboxLimit => MailboxFailureLimit > 0 ? MailboxFailureLimit : 20;

    internal int AddressLimit => AddressFailureLimit > 0 ? AddressFailureLimit : 10;

    internal TimeSpan Window => FailureWindow > TimeSpan.Zero ? FailureWindow : TimeSpan.FromMinutes(15);

    internal int LabelMax => MaxLabelLength > 0 ? MaxLabelLength : 64;
}
