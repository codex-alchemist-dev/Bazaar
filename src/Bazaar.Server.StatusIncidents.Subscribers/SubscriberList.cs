using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;
using Bazaar.Server.Security.Audit;
using Bazaar.Server.StatusIncidents.Abstractions;
using Cdax.Core;

namespace Bazaar.Server.StatusIncidents.Subscribers;

/// <summary>
/// The operator-managed list (doc 77 section 4.3). Only a human <c>user</c> holding <c>status.settings</c> may change or read it; no
/// capability binding means nobody does (fail closed). Each address needs a consent note. A change is audited before it is made and is
/// refused when the audit append fails; the audit payload holds a hash of the address, never the address (doc 77 section 14).
/// </summary>
public sealed class SubscriberList(
    ISubscriberStore store,
    IAuditLog audit,
    TimeProvider clock,
    IStatusCapabilityChecker? capabilities = null) : ISubscriberList
{
    public const int MaxAddressLength = 254;
    public const int MaxConsentNoteLength = 500;

    public async ValueTask<SubscriberOutcome> AddAsync(string address, string consentNote, Principal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!await MayManageAsync(actor, ct).ConfigureAwait(false))
        {
            return SubscriberOutcome.Denied;
        }

        var normalised = Normalise(address);
        if (normalised is null || !ValidNote(consentNote))
        {
            return SubscriberOutcome.Invalid;
        }

        var existing = await store.ListAsync(ct).ConfigureAwait(false);
        if (existing.Any(s => string.Equals(s.Address, normalised, StringComparison.Ordinal)))
        {
            return SubscriberOutcome.Duplicate;
        }

        await AppendAuditAsync(SubscriberAuditKinds.Add, actor, normalised, ct).ConfigureAwait(false);
        var added = await store.AddAsync(new Subscriber(normalised, consentNote.Trim(), actor, clock.GetUtcNow()), ct).ConfigureAwait(false);
        return added ? SubscriberOutcome.Ok : SubscriberOutcome.Duplicate;
    }

    public async ValueTask<SubscriberOutcome> RemoveAsync(string address, Principal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        if (!await MayManageAsync(actor, ct).ConfigureAwait(false))
        {
            return SubscriberOutcome.Denied;
        }

        var normalised = Normalise(address);
        if (normalised is null)
        {
            return SubscriberOutcome.Invalid;
        }

        await AppendAuditAsync(SubscriberAuditKinds.Remove, actor, normalised, ct).ConfigureAwait(false);
        return await store.RemoveAsync(normalised, ct).ConfigureAwait(false) ? SubscriberOutcome.Ok : SubscriberOutcome.NotFound;
    }

    public async ValueTask<IReadOnlyList<Subscriber>?> ListAsync(Principal actor, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(actor);
        return await MayManageAsync(actor, ct).ConfigureAwait(false) ? await store.ListAsync(ct).ConfigureAwait(false) : null;
    }

    /// <summary>
    /// Lower-cases and checks an address: one <c>@</c>, a dotted domain, no whitespace, control character, quote, angle bracket, comma or
    /// semicolon, so an address can never smuggle a header or a second recipient. Returns null when it is not acceptable.
    /// </summary>
    public static string? Normalise(string? address)
    {
        if (string.IsNullOrWhiteSpace(address))
        {
            return null;
        }

        var text = address.Trim().ToLowerInvariant();
        if (text.Length > MaxAddressLength || text.Any(c => char.IsWhiteSpace(c) || char.IsControl(c) || c is '<' or '>' or ',' or ';' or '"' or '\'' or '(' or ')' or '\\'))
        {
            return null;
        }

        var at = text.IndexOf('@', StringComparison.Ordinal);
        if (at < 1 || at != text.LastIndexOf('@') || at == text.Length - 1 || text.Length - at > 254)
        {
            return null;
        }

        var domain = text[(at + 1)..];
        return domain.Contains('.', StringComparison.Ordinal) && !domain.StartsWith('.') && !domain.EndsWith('.') && !domain.Contains("..", StringComparison.Ordinal)
            ? text
            : null;
    }

    /// <summary>A short, stable hash of an address for audit payloads and delivery keys.</summary>
    public static string AddressHash(string address) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(address)))[..16];

    private static bool ValidNote(string? note) =>
        !string.IsNullOrWhiteSpace(note) && note.Trim().Length <= MaxConsentNoteLength && !note.Any(c => char.IsControl(c) && c is not '\t');

    private async ValueTask<bool> MayManageAsync(Principal actor, CancellationToken ct) =>
        actor.Kind == PrincipalKind.User
        && capabilities is not null
        && await capabilities.HasAsync(actor, StatusCapabilities.Settings, ct).ConfigureAwait(false);

    private async ValueTask AppendAuditAsync(string kind, Principal actor, string address, CancellationToken ct)
    {
        var payload = new JsonObject { ["address_hash"] = AddressHash(address) };
        await audit.AppendAsync(new AuditEntry(clock.GetUtcNow(), actor.ToString(), kind, payload.ToJsonString()), ct).ConfigureAwait(false);
    }
}
