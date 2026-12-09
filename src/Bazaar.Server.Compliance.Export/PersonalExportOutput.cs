using Cdax.Portability;
using Cdax.Settings;

namespace Bazaar.Server.Compliance.Export;

/// <summary>Where a produced personal export goes. The port returns nothing but a reference: the files never travel through the DSR result.</summary>
public interface IPersonalExportOutput
{
    /// <summary>True when an output place is configured. When false the adapter refuses before it reads any personal data.</summary>
    Task<bool> IsConfiguredAsync(CancellationToken ct);

    /// <summary>Stores the files as one export and returns an opaque reference. Throws when it cannot store; nothing partial may remain.</summary>
    Task<string> StoreAsync(string exportId, IReadOnlyList<BundleFile> files, CancellationToken ct);
}

/// <summary>
/// <c>compliance.export.output_dir</c>: the directory that receives data-subject exports. Empty (the default) means none, and exports are
/// refused (fail closed). The files hold ciphertext envelopes and tombstones only.
/// </summary>
public static class ComplianceExportSettings
{
    /// <summary>Directory for data-subject export bundles. Empty means not configured.</summary>
    public static readonly SettingKey<string> OutputDirectory = new(
        "compliance.export.output_dir", string.Empty, SettingScope.Install, SettingRole.Owner,
        "Directory that receives data-subject export bundles (ciphertext envelopes and tombstones). Empty means not configured, and exports are refused.",
        validate: value => value.Length <= 1024 && !value.Contains('\0', StringComparison.Ordinal) ? null : "must be a path of at most 1024 characters.");

    /// <summary>Every setting of the module.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [OutputDirectory];
}

/// <summary>The module's contribution to the settings registry (doc 03).</summary>
public sealed class ComplianceExportSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => ComplianceExportSettings.All;
}

/// <summary>
/// Writes an export to a directory named by <see cref="ComplianceExportSettings.OutputDirectory"/>. The files are written into a hidden
/// working directory and renamed into place when all are written, so no partial export is left. On Unix the directories and files are
/// owner-only.
/// </summary>
public sealed class DirectoryPersonalExportOutput(ISettingStore settings) : IPersonalExportOutput
{
    /// <inheritdoc />
    public async Task<bool> IsConfiguredAsync(CancellationToken ct) =>
        !string.IsNullOrWhiteSpace(await settings.GetAsync(ComplianceExportSettings.OutputDirectory, cancellationToken: ct).ConfigureAwait(false));

    /// <inheritdoc />
    public async Task<string> StoreAsync(string exportId, IReadOnlyList<BundleFile> files, CancellationToken ct)
    {
        if (string.IsNullOrEmpty(exportId) || !exportId.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
            throw new ArgumentException("The export id is not a safe name.", nameof(exportId));
        var configured = await settings.GetAsync(ComplianceExportSettings.OutputDirectory, cancellationToken: ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(configured))
            throw new InvalidOperationException("No export output directory is configured.");

        var root = Path.GetFullPath(configured);
        var target = Path.Combine(root, exportId);
        var work = Path.Combine(root, "." + exportId + ".partial");
        if (Directory.Exists(target) || Directory.Exists(work))
            throw new IOException("The export already exists.");

        CreateOwnerOnly(root);
        CreateOwnerOnly(work);
        try
        {
            foreach (var file in files)
            {
                var path = Path.GetFullPath(Path.Combine(work, file.Path));
                if (file.Path.Length == 0 || Path.IsPathRooted(file.Path) || !path.StartsWith(work + Path.DirectorySeparatorChar, StringComparison.Ordinal))
                    throw new InvalidOperationException("An export file path leaves the export directory.");
                CreateOwnerOnly(Path.GetDirectoryName(path)!);
                var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
                if (!OperatingSystem.IsWindows())
                    options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                await using var stream = new FileStream(path, options);
                await stream.WriteAsync(file.Content, ct).ConfigureAwait(false);
            }

            Directory.Move(work, target);
        }
        catch
        {
            TryDelete(work);
            throw;
        }

        return exportId;
    }

    private static void CreateOwnerOnly(string directory)
    {
        if (Directory.Exists(directory))
            return;
        if (OperatingSystem.IsWindows())
            Directory.CreateDirectory(directory);
        else
            Directory.CreateDirectory(directory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private static void TryDelete(string directory)
    {
        try
        {
            Directory.Delete(directory, recursive: true);
        }
        catch (IOException)
        {
            // The failure that got us here is the one to report.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
