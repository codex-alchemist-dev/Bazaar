using System.Globalization;

namespace Bazaar.Server.Wire.Connection;

/// <summary>
/// How a principal travels in <see cref="Bazaar.Wire.Abstractions.WireAuthResult.Subject"/>, the opaque string a transport module
/// passes from its credential check to the connection layer (doc 90 section 9): <c>kind:id</c>.
/// </summary>
internal static class TransportPrincipal
{
    public static string Format(PrincipalRef principal) =>
        string.Create(CultureInfo.InvariantCulture, $"{principal.Kind}:{principal.Id:D}");

    public static bool TryParse(string? subject, out PrincipalRef principal)
    {
        principal = new PrincipalRef(Guid.Empty, "none");
        if (subject is null) return false;
        var colon = subject.IndexOf(':', StringComparison.Ordinal);
        if (colon <= 0 || !Guid.TryParseExact(subject.AsSpan(colon + 1), "D", out var id)) return false;
        principal = new PrincipalRef(id, subject[..colon]);
        return true;
    }
}
