namespace Bazaar.Server.ExportFramework;

/// <summary>What an export covers (doc 76 section 5.3): a kind and, except for the whole instance, the id inside that kind.</summary>
/// <param name="Kind">One of <see cref="ExportScopeNames"/>: <c>instance</c>, <c>gc</c>, <c>project</c> or <c>subject</c>.</param>
/// <param name="ScopeId">The GC, project or subject id. Null for <c>instance</c>.</param>
public sealed record ExportScope(string Kind, string? ScopeId)
{
    /// <summary>The whole instance.</summary>
    public static ExportScope Instance { get; } = new(ExportScopeNames.Instance, null);

    /// <summary>The scope kind as a flag, or false when <see cref="Kind"/> is not a known kind.</summary>
    public bool TryGetKind(out ExportScopeKinds kind)
    {
        kind = Kind switch
        {
            ExportScopeNames.Instance => ExportScopeKinds.Instance,
            ExportScopeNames.Gc => ExportScopeKinds.Gc,
            ExportScopeNames.Project => ExportScopeKinds.Project,
            ExportScopeNames.Subject => ExportScopeKinds.Subject,
            _ => ExportScopeKinds.None,
        };
        return kind != ExportScopeKinds.None;
    }

    /// <summary>
    /// True when the scope is well formed: a known kind, no id for <c>instance</c>, and for every other kind an id of 1 to 256
    /// characters with no control characters. The registry refuses anything else before a provider or a policy sees it.
    /// </summary>
    public bool IsWellFormed()
    {
        if (!TryGetKind(out var kind))
        {
            return false;
        }

        if (kind == ExportScopeKinds.Instance)
        {
            return ScopeId is null;
        }

        return ScopeId is { Length: >= 1 and <= 256 } id && !id.Any(char.IsControl);
    }
}

/// <summary>The scope kind names of doc 76 section 5.3.</summary>
public static class ExportScopeNames
{
    /// <summary>The whole instance.</summary>
    public const string Instance = "instance";

    /// <summary>One GC.</summary>
    public const string Gc = "gc";

    /// <summary>One project.</summary>
    public const string Project = "project";

    /// <summary>One data subject (a person's own data).</summary>
    public const string Subject = "subject";
}

/// <summary>The scope kinds a provider can serve, as flags.</summary>
[Flags]
public enum ExportScopeKinds
{
    /// <summary>None.</summary>
    None = 0,

    /// <summary>The whole instance.</summary>
    Instance = 1,

    /// <summary>One GC.</summary>
    Gc = 2,

    /// <summary>One project.</summary>
    Project = 4,

    /// <summary>One data subject.</summary>
    Subject = 8,

    /// <summary>Every kind.</summary>
    All = Instance | Gc | Project | Subject,
}
