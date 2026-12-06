using Cdax.Core;

namespace Bazaar.Server.ExportFramework;

/// <summary>
/// One export format, as its own provider module (doc 76 section 5.1). A provider never keeps its own copy of data and never decides
/// when it runs; the registry has already checked the caller's rights over the scope before <see cref="GenerateAsync"/> is called.
/// </summary>
public interface IExportProvider
{
    /// <summary>The provider id, for example <c>csv.table</c>. The same text as the <c>export:&lt;format-id&gt;</c> it provides.</summary>
    string Id { get; }

    /// <summary>The format version recorded on every run, a semver text.</summary>
    string FormatVersion { get; }

    /// <summary>True when the output can be re-imported against a snapshot (section 6.3).</summary>
    bool SupportsRoundTrip { get; }

    /// <summary>The scope kinds this provider serves.</summary>
    ExportScopeKinds SupportedScopes { get; }

    /// <summary>
    /// Streams the output. Consecutive chunks with the same <see cref="ExportChunk.Path"/> are one file; a file is finished when the path
    /// changes. Files are UTF-8 with LF endings where they are text (doc 44 section 4.1). May throw; the registry turns that into a result.
    /// </summary>
    IAsyncEnumerable<ExportChunk> GenerateAsync(ExportContext ctx, CancellationToken ct);
}

/// <summary>A piece of one output file.</summary>
/// <param name="Path">Relative path inside the run, forward slashes, no <c>..</c>.</param>
/// <param name="MediaType">The media type of the whole file.</param>
/// <param name="Data">The next bytes of the file.</param>
public readonly record struct ExportChunk(string Path, string MediaType, ReadOnlyMemory<byte> Data);

/// <summary>What a provider gets: the run, the checked request, a read-only data source and the round-trip token to embed.</summary>
/// <param name="RunId">The run id.</param>
/// <param name="Request">The request, already checked.</param>
/// <param name="Data">The source of records. Providers read through it and keep nothing.</param>
/// <param name="RoundTripToken">The signed token text to embed (section 6.3), or null when none was asked for.</param>
public sealed record ExportContext(string RunId, ExportRequest Request, IExportDataSource Data, string? RoundTripToken);

/// <summary>Read access to the records a provider formats. The owning modules implement it; a provider never sees a store.</summary>
public interface IExportDataSource
{
    /// <summary>
    /// Streams the rows of <paramref name="dataset"/> (for example <c>kanban_tasks</c>) that fall inside <paramref name="scope"/>. The
    /// source is not asked to check rights: the registry did, before the provider ran.
    /// </summary>
    IAsyncEnumerable<ExportRow> ReadAsync(string dataset, ExportScope scope, CancellationToken ct);
}

/// <summary>One record as ordered field names and text values. A null value is a missing value.</summary>
public sealed record ExportRow(IReadOnlyList<KeyValuePair<string, string?>> Fields)
{
    /// <summary>Builds a row from name and value pairs, keeping their order.</summary>
    public static ExportRow Of(params (string Name, string? Value)[] fields) =>
        new([.. fields.Select(f => new KeyValuePair<string, string?>(f.Name, f.Value))]);
}

/// <summary>What the registry lists for one provider.</summary>
public sealed record ExportProviderInfo(string Id, string FormatVersion, bool SupportsRoundTrip, ExportScopeKinds SupportedScopes);

/// <summary>Optional: a provider that can prove itself against a built-in fixture (doc 44 section 9 rule, doc 76 section 5.7).</summary>
public interface IExportProviderSelfTest
{
    /// <summary>Runs the built-in fixture and returns null when the output matches, otherwise a short reason.</summary>
    ValueTask<string?> SelfTestAsync(CancellationToken ct);
}

/// <summary>Decides whether a principal may export a scope (doc 44 section 4.1). The owner module implements it; there is no default that allows.</summary>
public interface IExportAccessPolicy
{
    /// <summary>
    /// True when <paramref name="requester"/> may export <paramref name="scope"/>: the owner everything, another human their own data and
    /// what their role reads. The registry refuses agents before it asks, so this is never asked about an agent.
    /// </summary>
    ValueTask<bool> CanExportAsync(Principal requester, ExportScope scope, CancellationToken ct);
}
