using System.Security.Cryptography;
using System.Text;

namespace Bazaar.Server.Gc.Create;

/// <summary>The rules for creating a GC that consumers share with the implementation (doc 40, section 5a).</summary>
public static class GcCreationRules
{
    /// <summary>The longest GC title, after trimming.</summary>
    public const int MaxTitleLength = 120;

    /// <summary>The default GC type key.</summary>
    public const string TypeKey = "general";

    /// <summary>The project GC type key.</summary>
    public const string ProjectTypeKey = "project";

    /// <summary>The direct-message GC type key.</summary>
    public const string DmTypeKey = "dm";

    /// <summary>
    /// A GC id derived from a seed (for example a trigger and its fire instant), so the same seed always names the same GC.
    /// The bytes are a SHA-256 prefix, not a random id, which is the point.
    /// </summary>
    public static Guid DeterministicGcId(string seed)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(seed);
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(seed));
        return new Guid(hash.AsSpan(0, 16));
    }
}

/// <summary>A request to create a GC if its id is new. Used by the feature modules that open rooms.</summary>
/// <param name="GcId">The GC id. Use <see cref="GcCreationRules.DeterministicGcId"/> for a retry-safe id.</param>
/// <param name="Title">The display title. Trimmed, and at most <see cref="GcCreationRules.MaxTitleLength"/> characters.</param>
/// <param name="CreatedBy">The creator's id, stored on the GC.</param>
/// <param name="Members">The members to add. Distinct, and at most the service's member cap.</param>
/// <param name="TypeKey">The GC type key. Defaults to <see cref="GcCreationRules.TypeKey"/> (general).</param>
/// <param name="Metadata">String metadata stored on the GC, or null for none.</param>
public sealed record GcCreateRequest(
    Guid GcId,
    string Title,
    Guid CreatedBy,
    IReadOnlyList<Guid> Members,
    string TypeKey = GcCreationRules.TypeKey,
    IReadOnlyDictionary<string, string>? Metadata = null);

/// <summary>Creates a GC from a request if its id is new. Feature modules depend on this, not on the implementation.</summary>
public interface IGcEnsurer
{
    /// <summary>Creates the GC and its members if the id is new; otherwise does nothing. True when this call created it.</summary>
    Task<bool> EnsureAsync(GcCreateRequest request, CancellationToken ct = default);
}

/// <summary>Thrown by <see cref="IGcEnsurer"/> for a rule break (blank title, duplicate or too many members, no members).</summary>
public sealed class GcCreateRefusedException(string message) : Exception(message);
