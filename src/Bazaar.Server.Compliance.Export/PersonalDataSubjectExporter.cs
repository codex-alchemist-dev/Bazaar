using System.Globalization;
using System.Security.Cryptography;
using Bazaar.Server.ExportFramework;
using Bazaar.Server.InstanceIdentity;
using Bazaar.Server.Portability;
using Cdax.Portability;
using Cdax.Settings;
using Microsoft.Extensions.DependencyInjection;

namespace Bazaar.Server.Compliance.Export;

/// <summary>
/// The adapter behind <see cref="IDataSubjectExporter"/> (doc 44 section 4.6, doc 48 section 12). It runs the personal-field exporter for
/// one person with the owner role and writes the files through <see cref="IPersonalExportOutput"/>. The port carries no owner-session flag
/// and no plaintext request, so the export is always ciphertext envelopes; plaintext stays behind the exporter's own gates (owner session,
/// the <c>portability.export.allow_plaintext_personal</c> setting, audit first) and is not reachable from here. An erased subject returns a
/// tombstone export (a success whose reference starts with <see cref="TombstonePrefix"/>), never an error. The caller (the DSR service) is
/// owner-only. Anything doubtful returns a refusal code and writes nothing.
/// The files are assembled into a signed bundle by <see cref="ExportBundleAssembler"/> (doc 44 section 5, doc 33): manifest.json with
/// SHA-256 per file, signed by the Identity-held <c>export</c> key through <see cref="IBundleManifestSigner"/>. The assembler needs an
/// in-process key to run its self-check, so it signs with a throwaway P-256 key that exists only for that call; the manifest is then
/// re-signed by the Identity key, the signature is verified against the key Identity reported, and only then is the bundle published.
/// The throwaway key signs nothing that leaves the process. Without an available Identity signer nothing is read and nothing is written.
/// </summary>
public sealed class PersonalDataSubjectExporter(IServiceProvider services, IPersonalExportOutput output, ISettingStore settings) : IDataSubjectExporter
{
    /// <summary>Reference prefix of an export that holds only a tombstone (the subject was erased).</summary>
    public const string TombstonePrefix = "tombstone-";

    /// <summary>Refusal: the personal-field exporter or its source is not composed.</summary>
    public const string ReasonNotConfigured = "exporter_not_configured";

    /// <summary>Refusal: no output directory is configured.</summary>
    public const string ReasonOutputNotConfigured = "export_output_not_configured";

    /// <summary>Refusal: no Identity export key is available to sign the bundle.</summary>
    public const string ReasonSigningNotConfigured = "export_signing_not_configured";

    /// <summary>Refusal: no instance id for the manifest: no override is set and the generated id is missing or unreadable.</summary>
    public const string ReasonInstanceNotConfigured = "export_instance_not_configured";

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

            var signer = services.GetService<IBundleManifestSigner>();
            if (signer is null || !await signer.IsAvailableAsync(ct).ConfigureAwait(false))
                return DataSubjectExportResult.Refused(ReasonSigningNotConfigured);

            var instanceId = await ResolveInstanceIdAsync(ct).ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(instanceId))
                return DataSubjectExportResult.Refused(ReasonInstanceNotConfigured);

            var subject = personId.ToString("N", CultureInfo.InvariantCulture);
            var scope = new PersonalExportScope(actor, PersonalExportRole.Owner, SubjectIds: new HashSet<string>([subject], StringComparer.Ordinal));
            var result = await exporter.ExportAsync(scope, ct).ConfigureAwait(false);

            var tombstone = result.Files.Any(f => f.Path.EndsWith(".tombstone.json", StringComparison.Ordinal));
            var createdAt = (services.GetService<TimeProvider>() ?? TimeProvider.System).GetUtcNow();
            var name = (tombstone ? TombstonePrefix : "personal-")
                + ExportBundleAssembler.DirectoryName(instanceId, createdAt) + "-"
                + Guid.CreateVersion7().ToString("N", CultureInfo.InvariantCulture)[^8..];
            var stored = await AssembleAndSignAsync(name, instanceId, createdAt, result.Files, signer, ct).ConfigureAwait(false);
            return DataSubjectExportResult.Done(stored, result.Files.Count);
        }
        catch (PersonalExportRefusedException ex)
        {
            return DataSubjectExportResult.Refused(ex.Reason == PersonalExportRefusal.SubjectOutOfScope
                ? ReasonSubjectUnknown
                : "export_refused_" + ToSnake(ex.Reason.ToString()));
        }
        catch (InvalidOperationException ex) when (ex.Message == ReasonSigningNotConfigured)
        {
            return DataSubjectExportResult.Refused(ReasonSigningNotConfigured);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return DataSubjectExportResult.Refused(ReasonFailed);
        }
    }

    /// <summary>
    /// The operator's override when it is set, else the instance id generated at setup (docs/design/48 section 12, PROPOSED), else null.
    /// A source that cannot be read counts as no id, so the export refuses and never invents one.
    /// </summary>
    private async Task<string?> ResolveInstanceIdAsync(CancellationToken ct)
    {
        var configured = await settings.GetAsync(ComplianceExportSettings.InstanceId, cancellationToken: ct).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(configured))
            return configured;
        if (services.GetService<IInstanceIdSource>() is not { } source)
            return null;
        try
        {
            return await source.GetAsync(ct).ConfigureAwait(false);
        }
#pragma warning disable CA1031 // An unreachable store means no id: the export refuses.
        catch (Exception ex) when (ex is not OperationCanceledException)
#pragma warning restore CA1031
        {
            return null;
        }
    }

    private async Task<string> AssembleAndSignAsync(
        string name, string instanceId, DateTimeOffset createdAt, IReadOnlyList<BundleFile> files, IBundleManifestSigner signer, CancellationToken ct)
    {
        var staged = await output.BeginAsync(name, ct).ConfigureAwait(false);
        try
        {
            var source = new DelegateBundleSource("personal.v1", async (sink, token) =>
            {
                foreach (var file in files.OrderBy(f => f.Path, StringComparer.Ordinal))
                {
                    await using var stream = await sink.OpenAsync(file.Path, token).ConfigureAwait(false);
                    await stream.WriteAsync(file.Content, token).ConfigureAwait(false);
                }
            });
            using var scratch = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            var assembled = await ExportBundleAssembler.AssembleAsync(
                [source],
                new BundleAssemblyOptions { InstanceId = instanceId, CreatedAt = createdAt, SigningKey = scratch, OutputDirectory = staged },
                ct).ConfigureAwait(false);

            var manifestPath = Path.Combine(assembled.Directory, ExportBundleWriter.ManifestFileName);
            var manifest = await File.ReadAllBytesAsync(manifestPath, ct).ConfigureAwait(false);
            var signed = await signer.SignManifestAsync(manifest, ct).ConfigureAwait(false);
            if (!signed.Ok || signed.Signature is null || signed.PublicKey is null)
                throw new InvalidOperationException(ReasonSigningNotConfigured);
            if (!BundleSigner.VerifyManifest(manifest, signed.Signature, signed.PublicKey))
                throw new InvalidOperationException("The Identity signature does not verify.");
            await File.WriteAllBytesAsync(Path.Combine(assembled.Directory, BundleSigner.SignatureFileName), signed.Signature, ct).ConfigureAwait(false);
            await File.WriteAllBytesAsync(Path.Combine(assembled.Directory, BundleSigner.PublicKeyFileName), signed.PublicKey, ct).ConfigureAwait(false);
            return await output.PublishAsync(name, assembled.Directory, ct).ConfigureAwait(false);
        }
        catch
        {
            await output.AbortAsync(name).ConfigureAwait(false);
            throw;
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
