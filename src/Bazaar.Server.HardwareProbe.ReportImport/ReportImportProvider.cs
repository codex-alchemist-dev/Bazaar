using System.Globalization;
using Cdax.Settings;

namespace Bazaar.Server.HardwareProbe.ReportImport;

/// <summary>Reads the text reports of the directories the operator listed. The only place this module touches the filesystem.</summary>
public interface IReportFileSource
{
    /// <summary>
    /// The text of each report file directly inside each directory. Implementations read text only, cap the file size, never execute
    /// anything and never follow a link out of a configured directory (doc 74 section 11). Unreadable files are skipped.
    /// </summary>
    Task<IReadOnlyList<string>> ReadReportsAsync(IReadOnlyList<string> directories, CancellationToken ct);
}

/// <summary>
/// The report import facet provider (doc 74 section 5.4). Off until the operator consents (<c>hardware.report_import.enabled</c>) and
/// reads only the directories in <c>hardware.report_import.paths</c>, so with no consent or no path it reads nothing. Its claims are
/// <see cref="ClaimConfidence.Imported"/>, the lowest, so an OS fact always wins a merge, and a GPU is matched to an existing device
/// by name so a report corrects shader counts instead of adding a second device.
/// </summary>
public sealed class ReportImportProvider(IReportFileSource files, ISettingStore? settings, Func<IHardwareProfileReader?>? profiles = null) : IHardwareFacetProvider
{
    /// <inheritdoc />
    public string ProviderId => "report-import";

    /// <inheritdoc />
    public ProbeApplicability Applicability => ProbeApplicability.Applicable;

    /// <inheritdoc />
    public async Task<FacetResult> ProbeAsync(ProbeContext context, CancellationToken ct)
    {
        if (settings is null || !await ReadAsync(HardwareSettings.ReportImportEnabled, ct).ConfigureAwait(false))
        {
            return FacetResult.Empty;
        }

        var paths = await ReadAsync(HardwareSettings.ReportImportPaths, ct).ConfigureAwait(false);
        if (paths.Count == 0)
        {
            return FacetResult.Empty;
        }

        var texts = await files.ReadReportsAsync(paths, ct).ConfigureAwait(false);
        var known = await KnownGpusAsync(context, ct).ConfigureAwait(false);
        var claims = new List<FacetClaim>();
        var index = 0;
        foreach (var text in texts)
        {
            var source = ReportParser.Detect(text) switch
            {
                ReportFormat.CpuZ => "report_import.cpuz",
                ReportFormat.HwInfo => "report_import.hwinfo",
                _ => "report_import.report",
            };
            foreach (var gpu in ReportParser.ParseGpus(text))
            {
                var key = known.TryGetValue(gpu.Name, out var existing) ? existing : HardwareFacts.HashedKey("gpu:name", gpu.Name, index);
                index++;
                claims.Add(new FacetClaim(FacetKind.Gpu, key, HardwareFacts.Name, gpu.Name, source, ClaimConfidence.Imported));
                if (gpu.ShaderCount is { } shaders)
                {
                    claims.Add(new FacetClaim(FacetKind.Gpu, key, HardwareFacts.ShaderCount, shaders.ToString(CultureInfo.InvariantCulture), source, ClaimConfidence.Imported));
                }

                if (gpu.VramBytes is { } vram)
                {
                    claims.Add(new FacetClaim(FacetKind.Gpu, key, HardwareFacts.VramBytes, vram.ToString(CultureInfo.InvariantCulture), source, ClaimConfidence.Imported));
                }
            }
        }

        return new FacetResult(claims, []);
    }

    private async Task<Dictionary<string, string>> KnownGpusAsync(ProbeContext context, CancellationToken ct)
    {
        var known = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var reader = profiles?.Invoke();
        var profile = reader is null ? null : await reader.CurrentAsync(context.DeviceId, ct).ConfigureAwait(false);
        if (profile is null)
        {
            return known;
        }

        foreach (var device in profile.Devices(FacetKind.Gpu))
        {
            if (profile.Get(device, HardwareFacts.Name) is { } name)
            {
                known.TryAdd(name.Trim(), device);
            }
        }

        return known;
    }

    private async Task<T> ReadAsync<T>(SettingKey<T> key, CancellationToken ct)
    {
        try
        {
            return await settings!.GetAsync(key, string.Empty, ct).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is InvalidSettingValueException or InvalidOperationException)
        {
            return key.Default;
        }
    }
}

/// <summary>
/// Reads <c>*.txt</c> files directly inside each configured directory. Text only, at most <see cref="MaxBytes"/> per file and
/// <see cref="MaxFiles"/> per directory, never recursive, and a file or directory that is a link is skipped so a link cannot lead out of
/// a configured path.
/// </summary>
public sealed class DirectoryReportFileSource : IReportFileSource
{
    /// <summary>Largest report read, in bytes.</summary>
    public const int MaxBytes = 2 * 1024 * 1024;

    /// <summary>Most reports read per directory.</summary>
    public const int MaxFiles = 20;

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> ReadReportsAsync(IReadOnlyList<string> directories, CancellationToken ct)
    {
        var texts = new List<string>();
        foreach (var directory in directories)
        {
            if (!Directory.Exists(directory) || new DirectoryInfo(directory).LinkTarget is not null)
            {
                continue;
            }

            IEnumerable<string> files;
            try
            {
                files = Directory.EnumerateFiles(directory, "*.txt", SearchOption.TopDirectoryOnly).Order(StringComparer.Ordinal).Take(MaxFiles).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (var path in files)
            {
                var info = new FileInfo(path);
                if (info.LinkTarget is not null || info.Length > MaxBytes)
                {
                    continue;
                }

                try
                {
                    texts.Add(await File.ReadAllTextAsync(path, ct).ConfigureAwait(false));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    // An unreadable report changes nothing.
                }
            }
        }

        return texts;
    }
}
