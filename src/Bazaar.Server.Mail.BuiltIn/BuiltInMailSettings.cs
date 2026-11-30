using System.Net;
using Cdax.Settings;

namespace Bazaar.Server.Mail.BuiltIn;

/// <summary>
/// The built-in mail server's settings (doc 22, "Built-in SMTP/IMAP server module", settings). The listeners start only when
/// <c>mail.enabled</c> is true and <c>mail.backend</c> is <c>builtin_server</c>; these keys add no other switch. The numeric limits
/// are floors: a value may be lower (stricter) and never higher. A non-loopback bind needs Tier 2 approval as a setting and the host's
/// <c>OwnerApprovedWideBind</c> flag as well, so a setting alone cannot expose the listeners.
/// </summary>
public static class BuiltInMailSettings
{
    /// <summary>The value that means 127.0.0.1.</summary>
    public const string LoopbackBind = "loopback";

    public static readonly SettingKey<int> SmtpPort = new(
        "mail.builtin.smtp_port", 25, SettingScope.Install, SettingRole.Operator,
        "TCP port of the receive listener (inbound mail for local mailboxes). Default 25.",
        validate: ValidPort);

    public static readonly SettingKey<int> SubmissionPort = new(
        "mail.builtin.submission_port", 587, SettingScope.Install, SettingRole.Operator,
        "TCP port of the submission listener (authenticated, TLS only). Default 587.",
        validate: ValidPort);

    public static readonly SettingKey<int> ImapPort = new(
        "mail.builtin.imap_port", BuiltInMailFloors.ImapDefaultPort, SettingScope.Install, SettingRole.Operator,
        "TCP port of the IMAP listener (read side for mail clients, implicit TLS only, never plaintext). Default 993.",
        validate: ValidPort);

    public static readonly SettingKey<string> Bind = new(
        "mail.builtin.bind", LoopbackBind, SettingScope.Install, SettingRole.Operator,
        "Where the mail listeners bind: 'loopback' (default) or an IP address. A non-loopback bind needs owner approval.",
        ApprovalTier.Tier2,
        validate: value => ParseBind(value) is null ? "must be 'loopback' or an IP address." : null,
        requiresApprovalFor: value => ParseBind(value) is { } address && !IPAddress.IsLoopback(address));

    public static readonly SettingKey<int> MaxRecipients = new(
        "mail.builtin.max_recipients", BuiltInMailFloors.MaxRecipients, SettingScope.Install, SettingRole.Operator,
        "Recipients accepted per message. At most 100 (the floor); lower is stricter.",
        validate: value => AtMost(value, BuiltInMailFloors.MaxRecipients));

    public static readonly SettingKey<int> AuthFailuresPerIpHour = new(
        "mail.builtin.auth_failures_per_ip_hour", BuiltInMailFloors.MaxAuthFailuresPerIpHour, SettingScope.Install, SettingRole.Operator,
        "Failed logins per client address per hour before the address is refused. At most 10; lower is stricter.",
        validate: value => AtMost(value, BuiltInMailFloors.MaxAuthFailuresPerIpHour));

    public static readonly SettingKey<int> ConnectionsPerIp = new(
        "mail.builtin.connections_per_ip", BuiltInMailFloors.MaxConnectionsPerIp, SettingScope.Install, SettingRole.Operator,
        "Open connections per client address. At most 10; lower is stricter.",
        validate: value => AtMost(value, BuiltInMailFloors.MaxConnectionsPerIp));

    public static readonly SettingKey<int> ImapMaxFetchMessages = new(
        "mail.builtin.imap_max_fetch_messages", BuiltInMailFloors.ImapMaxFetchMessages, SettingScope.Install, SettingRole.Operator,
        "Messages one IMAP FETCH, STORE or SEARCH may touch. At most 5000 (the floor); lower is stricter. A FETCH that reads bodies is also held to 50.",
        validate: value => AtMost(value, BuiltInMailFloors.ImapMaxFetchMessages));

    public static readonly SettingKey<int> ImapMaxSessionMinutes = new(
        "mail.builtin.imap_max_session_minutes", (int)BuiltInMailFloors.ImapMaxSession.TotalMinutes, SettingScope.Install, SettingRole.Operator,
        "Longest an IMAP session lasts, in minutes. At most 30 (the floor); lower is stricter.",
        validate: value => AtMost(value, (int)BuiltInMailFloors.ImapMaxSession.TotalMinutes));

    /// <summary>Every key this module registers.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } =
        [SmtpPort, SubmissionPort, ImapPort, Bind, MaxRecipients, AuthFailuresPerIpHour, ConnectionsPerIp, ImapMaxFetchMessages, ImapMaxSessionMinutes];

    /// <summary>The listener address for a bind value, or null when it is neither <c>loopback</c> nor an IP literal.</summary>
    public static IPAddress? ParseBind(string value)
    {
        if (value.Equals(LoopbackBind, StringComparison.OrdinalIgnoreCase))
        {
            return IPAddress.Loopback;
        }

        return IPAddress.TryParse(value, out var address) ? address : null;
    }

    private static string? ValidPort(int value) => value is >= 1 and <= 65535 ? null : "must be 1 to 65535.";

    private static string? AtMost(int value, int floor) => value >= 1 && value <= floor ? null : $"must be 1 to {floor} (the floor).";
}

/// <summary>The built-in mail module's contribution to the settings registry (doc 03). The host composes it with the other keys.</summary>
public sealed class BuiltInMailSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => BuiltInMailSettings.All;
}
