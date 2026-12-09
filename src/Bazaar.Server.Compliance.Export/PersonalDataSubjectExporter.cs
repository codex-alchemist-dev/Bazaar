using System.Globalization;
using Bazaar.Server.Portability;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Compliance.Export;

/// <summary>
/// The adapter behind <see cref="IDataSubjectExporter"/> (doc 44 section 4.6, doc 48 section 12). It runs the personal-field exporter for
/// one person with the owner role and writes the files through <see cref="IPersonalExportOutput"/>. The port carries no owner-session flag
/// and no plaintext request, so the export is always ciphertext envelopes; plaintext stays behind the exporter's own gates (owner session,
/// the <c>portability.export.allow_plaintext_personal</c> setting, audit first) and is not reachable from here. An erased subject returns a
/// tombstone export (a success whose reference starts with <see cref="TombstonePrefix"/>), never an error. The caller (the DSR service) is
/// owner-only. Anything doubtful returns a refusal code and writes nothing.
/// </summary>
public sealed class PersonalDataSubjectExporter(IServiceProvider services, IPersonalExportOutput output) : IDataSubjectExporter
{
    /// <summary>Reference prefix of an export that holds only a tombstone (the subject was erased).</summary>
    public const string TombstonePrefix = "tombstone-";

    /// <summary>Refusal: the personal-field exporter or its source is not composed.</summary>
    public const string ReasonNotConfigured = "exporter_not_configured";

    /// <summary>Refusal: no output directory is configured.</summary>
    public const string ReasonOutputNotConfigured = "export_output_not_configured";

    /// <summary>Refusal: the person has no personal data record.</summary>
    public const string ReasonSubjectUnknown = "subject_unknown";

    /// <summary>Refusal: the export could not be produced or stored.</summary>
    public const string ReasonFailed = "export_failed";

    /// <inheritdoc />
    public async Task<DataSubjectExportResult> ExportAsync(Guid personId, string actor, CancellationToken ct = default)
    {
        if (personId == Guid.Empty || string.IsNullOrWhiteSpace(actor))
            return DataSubjectExportResult.Refused(ReasonSubjectUnknown);

        PersonalFieldExporter exporter;
        try
        {
            exporter = services.GetRequiredService<PersonalFieldExporter>();
        }
        catch (InvalidOperationException)
        {
            return DataSubjectExportResult.Refused(ReasonNotConfigured);
        }

        try
        {
            if (!await output.IsConfiguredAsync(ct).ConfigureAwait(false))
                return DataSubjectExportResult.Refused(ReasonOutputNotConfigured);

            var subject = personId.ToString("N", CultureInfo.InvariantCulture);
            var scope = new PersonalExportScope(actor, PersonalExportRole.Owner, SubjectIds: new HashSet<string>([subject], StringComparer.Ordinal));
            var result = await exporter.ExportAsync(scope, ct).ConfigureAwait(false);

            var tombstone = result.Files.Any(f => f.Path.EndsWith(".tombstone.json", StringComparison.Ordinal));
            var exportId = (tombstone ? TombstonePrefix : "personal-") + Guid.CreateVersion7().ToString("N", CultureInfo.InvariantCulture);
            var stored = await output.StoreAsync(exportId, result.Files, ct).ConfigureAwait(false);
            return DataSubjectExportResult.Done(stored, result.Files.Count);
        }
        catch (PersonalExportRefusedException ex)
        {
            return DataSubjectExportResult.Refused(ex.Reason == PersonalExportRefusal.SubjectOutOfScope
                ? ReasonSubjectUnknown
                : "export_refused_" + ToSnake(ex.Reason.ToString()));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return DataSubjectExportResult.Refused(ReasonFailed);
        }
    }

    private static string ToSnake(string pascal)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in pascal)
        {
            if (char.IsUpper(c) && sb.Length > 0)
                sb.Append('_');
            sb.Append(char.ToLowerInvariant(c));
        }

        return sb.ToString();
    }
}
