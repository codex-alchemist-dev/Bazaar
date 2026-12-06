using Cdax.Core;

namespace Bazaar.Server.Settings;

/// <summary>
/// Turns the free-text actor labels older callers pass (for example <c>host:setup-plan</c> or <c>operator-test</c>) into a
/// <see cref="Principal"/>. Canonical <c>kind:id</c> text keeps its kind; anything else becomes a principal of the fallback
/// kind with the characters a principal id forbids (colons, whitespace, slashes) replaced by <c>-</c>. The Principal rules
/// are not relaxed.
/// </summary>
public static class SettingActorPrincipals
{
    private const int _maxIdLength = 128;

    /// <summary>The principal for <paramref name="label"/>; <paramref name="fallbackKind"/> is used when it is not canonical.</summary>
    public static Principal From(string label, PrincipalKind fallbackKind = PrincipalKind.Service)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(label);
        if (Principal.TryParse(label, out var parsed) && parsed is not null)
        {
            return parsed;
        }

        var id = string.Create(Math.Min(label.Length, _maxIdLength), label, static (span, text) =>
        {
            for (var i = 0; i < span.Length; i++)
            {
                var c = text[i];
                span[i] = char.IsControl(c) || char.IsWhiteSpace(c) || c is ':' or '/' ? '-' : c;
            }
        });
        return Principal.Create(fallbackKind, id);
    }
}
