using System.Globalization;

namespace Bazaar.Server.CredentialBroker.Wag;

/// <summary>Why the issuer or the token client refused. Typed so the broker can show the owner who must act.</summary>
public enum WagRefusal
{
    /// <summary><c>Bazaar:Wag:Enabled</c> is off (the default).</summary>
    Disabled = 1,

    /// <summary><c>Issuer</c> is missing or not an https URL without query or fragment.</summary>
    IssuerInvalid = 2,

    /// <summary>An option is outside its range; a value above a ceiling is refused, never clamped.</summary>
    OptionsInvalid = 3,

    /// <summary>The signing service, its <c>wag</c> key or the audit log is missing or refused. Never another key.</summary>
    SigningUnavailable = 4,

    /// <summary>The per-audience cap <c>MaxAssertionsPerMinute</c> is used up.</summary>
    RateLimited = 5,

    /// <summary>The request is malformed (agent id, audience, resource or scope).</summary>
    InvalidRequest = 6,
}

/// <summary>
/// Settings under <c>Bazaar:Wag</c> (doc 97 settings table). Off by default; nothing is signed until the operator enables the module and
/// names the issuer.
/// </summary>
public sealed record WagOptions
{
    /// <summary>The lowest <see cref="AssertionSeconds"/>.</summary>
    public const int MinAssertionSeconds = 1;

    /// <summary>The highest <see cref="AssertionSeconds"/>. Above it is refused, not clamped.</summary>
    public const int MaxAssertionSeconds = 300;

    /// <summary>The lowest <see cref="MaxAssertionsPerMinute"/>.</summary>
    public const int MinAssertionsPerMinute = 1;

    /// <summary>The highest <see cref="MaxAssertionsPerMinute"/>.</summary>
    public const int MaxAssertionsPerMinuteCeiling = 600;

    /// <summary>Off: no <c>wag</c> key, no kind, no endpoint.</summary>
    public bool Enabled { get; init; }

    /// <summary>The <c>iss</c> claim: an https URL with no query or fragment. With none set the module refuses to mint.</summary>
    public string? Issuer { get; init; }

    /// <summary>Assertion lifetime in seconds (1 to 300).</summary>
    public int AssertionSeconds { get; init; } = 60;

    /// <summary>Assertions per audience per minute (1 to 600).</summary>
    public int MaxAssertionsPerMinute { get; init; } = 30;

    /// <summary>Allows <c>nickname</c> in assertions when the request also asks for it. Owner choice 2026-12-09: off by default.</summary>
    public bool IncludeNickname { get; init; }

    /// <summary>Allows <c>roles</c> in assertions when the request also asks for it. Owner choice 2026-12-09: off by default.</summary>
    public bool IncludeRoles { get; init; }

    /// <summary>Publishes issuer metadata and the JWKS. Owner choice 2026-12-09: paste-only by default. This module only carries the flag.</summary>
    public bool PublishMetadata { get; init; }

    /// <summary>
    /// Lets the token client send the request over plain http, but only to <c>127.0.0.1</c> or <c>::1</c> (a loopback authorization server in tests
    /// or a local sidecar). Off by default; every other host still needs https.
    /// </summary>
    public bool AllowLoopbackHttp { get; init; }

    /// <summary>Null when the options are usable, else the refusal and a fixed reason text.</summary>
    public (WagRefusal Refusal, string Reason)? Check()
    {
        if (!Enabled)
        {
            return (WagRefusal.Disabled, "Bazaar:Wag:Enabled is off.");
        }

        if (!IsValidIssuer(Issuer))
        {
            return (WagRefusal.IssuerInvalid, "Bazaar:Wag:Issuer must be an https URL with no query or fragment.");
        }

        if (AssertionSeconds is < MinAssertionSeconds or > MaxAssertionSeconds)
        {
            return (WagRefusal.OptionsInvalid, "Bazaar:Wag:AssertionSeconds must be 1 to 300; it is refused, not clamped.");
        }

        if (MaxAssertionsPerMinute is < MinAssertionsPerMinute or > MaxAssertionsPerMinuteCeiling)
        {
            return (WagRefusal.OptionsInvalid, "Bazaar:Wag:MaxAssertionsPerMinute must be 1 to 600.");
        }

        return null;
    }

    /// <summary>True for an absolute https URL with a host and no query, fragment or user info.</summary>
    public static bool IsValidIssuer(string? issuer) =>
        Uri.TryCreate(issuer, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.Host.Length > 0
        && uri.UserInfo.Length == 0
        && uri.Query.Length == 0
        && uri.Fragment.Length == 0
        && !issuer!.Contains('?', StringComparison.Ordinal)
        && !issuer.Contains('#', StringComparison.Ordinal);

    /// <summary>
    /// Reads the options from configuration without reflection. An unparsable number becomes 0 (outside its range, so refused); an
    /// unparsable flag stays off.
    /// </summary>
    public static WagOptions FromValues(Func<string, string?> get)
    {
        ArgumentNullException.ThrowIfNull(get);
        var defaults = new WagOptions();
        return new WagOptions
        {
            Enabled = Flag(get("Enabled")),
            Issuer = get("Issuer"),
            AssertionSeconds = Number(get("AssertionSeconds"), defaults.AssertionSeconds),
            MaxAssertionsPerMinute = Number(get("MaxAssertionsPerMinute"), defaults.MaxAssertionsPerMinute),
            IncludeNickname = Flag(get("IncludeNickname")),
            IncludeRoles = Flag(get("IncludeRoles")),
            PublishMetadata = Flag(get("PublishMetadata")),
            AllowLoopbackHttp = Flag(get("AllowLoopbackHttp")),
        };
    }

    private static bool Flag(string? text) => bool.TryParse(text, out var value) && value;

    private static int Number(string? text, int fallback) =>
        string.IsNullOrWhiteSpace(text) ? fallback : int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out var value) ? value : 0;
}
