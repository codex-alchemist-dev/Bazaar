using System.Globalization;

namespace Bazaar.RyuseiFuda.Revive;

/// <summary>The source key of a resume wake: <c>kanban:resume:&lt;task id&gt;:&lt;n&gt;</c>.</summary>
public static class ReviveKey
{
    /// <summary>The key prefix.</summary>
    public const string Prefix = "kanban:resume:";

    /// <summary>Builds the key for the card's <paramref name="n"/>th resume.</summary>
    public static string Build(Guid taskId, int n) => string.Create(CultureInfo.InvariantCulture, $"{Prefix}{taskId:D}:{n}");

    /// <summary>Reads the card id and the resume number from a key. False when <paramref name="sourceRef"/> is not a resume key.</summary>
    public static bool TryParse(string? sourceRef, out Guid taskId, out int n)
    {
        taskId = Guid.Empty;
        n = 0;
        if (sourceRef is null || !sourceRef.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var rest = sourceRef.AsSpan(Prefix.Length);
        var colon = rest.IndexOf(':');
        return colon > 0
            && Guid.TryParse(rest[..colon], out taskId)
            && int.TryParse(rest[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out n);
    }
}
