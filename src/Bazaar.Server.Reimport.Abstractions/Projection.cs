namespace Bazaar.Server.Reimport;

/// <summary>A theirs value that could not be read as its field's type. Reported to the human, never written and never silently dropped.</summary>
public sealed record RejectedField(string TargetKind, string TargetId, string Field, string? Value, string Reason);

/// <summary>
/// Per-target field projection (doc 76 section 6.2, Resibo field-mapping lesson). An export is a lossier view than the stored object, so
/// base, ours and theirs are all brought into one representation before they are compared. A pure round trip with no edit then reports
/// no change.
/// </summary>
public interface IFieldProjection
{
    /// <summary>Normalises one value to its canonical text, or returns false with the reason it cannot be read as the field's type.</summary>
    bool TryProject(string field, string? value, out string? projected, out string? reason);
}

/// <summary>The identity projection: every value is already canonical.</summary>
public sealed class IdentityFieldProjection : IFieldProjection
{
    /// <summary>The shared instance.</summary>
    public static IdentityFieldProjection Instance { get; } = new();

    /// <inheritdoc />
    public bool TryProject(string field, string? value, out string? projected, out string? reason)
    {
        projected = value;
        reason = null;
        return true;
    }
}

/// <summary>The projected fields of one side plus the fields that failed projection.</summary>
public sealed record ProjectedFields(IReadOnlyDictionary<string, string?> Fields, IReadOnlyList<RejectedField> Rejected);

/// <summary>Applies an <see cref="IFieldProjection"/> to a whole field map.</summary>
public static class FieldProjector
{
    /// <summary>
    /// Projects every field. A field that cannot be projected is left out of <see cref="ProjectedFields.Fields"/> and listed in
    /// <see cref="ProjectedFields.Rejected"/> with its raw value and reason.
    /// </summary>
    public static ProjectedFields Project(
        IFieldProjection projection, string targetKind, string targetId, IReadOnlyDictionary<string, string?> fields)
    {
        ArgumentNullException.ThrowIfNull(projection);
        ArgumentNullException.ThrowIfNull(fields);
        var ok = new Dictionary<string, string?>(fields.Count, StringComparer.Ordinal);
        var rejected = new List<RejectedField>();
        foreach (var (field, value) in fields)
        {
            if (projection.TryProject(field, value, out var projected, out var reason))
            {
                ok[field] = projected;
            }
            else
            {
                rejected.Add(new RejectedField(targetKind, targetId, field, value, reason ?? "value cannot be read as the field's type"));
            }
        }

        return new ProjectedFields(ok, rejected);
    }
}
