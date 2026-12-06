namespace Bazaar.Degradation;

/// <summary>
/// One part of a module that cannot work because a service from another module is not installed or not enabled. The rest of the
/// module keeps running (docs/design/BAZAAR-COMPONENTS.md section 4.3). Plain text, no secrets.
/// </summary>
/// <param name="Module">The id of the module that owns the part, for example <c>time-machine</c>.</param>
/// <param name="Part">The part's name inside that module, for example <c>replay</c>.</param>
/// <param name="Missing">The service type names the part needs and does not have.</param>
public sealed record DegradedPart(string Module, string Part, IReadOnlyList<string> Missing)
{
    /// <summary>The label shown on a health check: <c>module:part</c>.</summary>
    public string Name => Module + ":" + Part;

    /// <summary>A short, secret-free sentence that says what is missing.</summary>
    public string Reason => "unavailable, needs " + string.Join(", ", Missing);
}

/// <summary>
/// What a part needs from other modules, declared at registration. The Degradation module reads these when health is asked for and
/// reports each part as healthy or degraded. Declaring a need changes no behaviour by itself.
/// </summary>
/// <param name="Module">The id of the module that owns the part.</param>
/// <param name="Part">The part's name.</param>
/// <param name="Needs">The service types the part resolves from other modules.</param>
public sealed record DegradationNeed(string Module, string Part, IReadOnlyList<Type> Needs);

/// <summary>Takes reports of parts that fell back to "unavailable" while the process runs. Optional: no report is lost if it is absent.</summary>
public interface IDegradedParts
{
    /// <summary>Records that a part fell back because <paramref name="missing"/> services were not registered.</summary>
    /// <param name="moduleId">The id of the owning module.</param>
    /// <param name="part">The part's name.</param>
    /// <param name="missing">The service type names that were not available.</param>
    void Report(string moduleId, string part, IReadOnlyList<string> missing);

    /// <summary>The parts reported so far, one entry per module and part.</summary>
    IReadOnlyList<DegradedPart> Snapshot();
}

/// <summary>
/// Thrown by an "unavailable" stand-in when a caller uses a part whose services are missing. A request handler turns it into an
/// "unavailable" answer, never a crash.
/// </summary>
public sealed class PartUnavailableException : InvalidOperationException
{
    /// <summary>Creates the exception for one part.</summary>
    /// <param name="part">The degraded part.</param>
    public PartUnavailableException(DegradedPart part)
        : base($"{part.Name} is {part.Reason}.")
    {
        Part = part;
    }

    /// <summary>The part that is unavailable.</summary>
    public DegradedPart Part { get; }
}
