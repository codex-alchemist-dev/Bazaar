using Cdax.Portability;
using Cdax.Settings;

namespace Bazaar.Server.Compliance.Export;

/// <summary>Where a produced personal export goes. The port returns nothing but a reference: the files never travel through the DSR result.</summary>
public interface IPersonalExportOutput
{
    /// <summary>True when an output place is configured. When false the adapter refuses before it reads any personal data.</summary>
    Task<bool> IsConfiguredAsync(CancellationToken ct);

    /// <summary>
    /// Opens a private staging area for one export and returns its path. The bundle is assembled and signed there, then
    /// <see cref="PublishAsync"/> moves it into place, so no partial or unsigned export is ever visible. Throws when none is configured.
    /// </summary>
    Task<string> BeginAsync(string exportName, CancellationToken ct);

    /// <summary>Moves the finished bundle directory from staging to its final place and returns the opaque reference. Removes the staging area.</summary>
    Task<string> PublishAsync(string exportName, string stagedBundleDirectory, CancellationToken ct);

    /// <summary>Discards the staging area of a failed export. Never throws.</summary>
    Task AbortAsync(string exportName);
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
        "Directory that receives data-subject export bundles (ciphertext envelopes and tombstones). Override only: empty uses the instance id generated at setup, and exports are refused when there is none.",
        validate: value => value.Length <= 1024 && !value.Contains('\0', StringComparison.Ordinal) ? null : "must be a path of at most 1024 characters.");

    /// <summary>
    /// An override for the instance id written to each export's manifest and directory name. Empty (the default) means use the id generated
    /// once at setup (<c>Bazaar.Server.InstanceIdentity</c>, docs/design/48 section 12, PROPOSED). With neither, exports are refused (fail closed).
    /// </summary>
    public static readonly SettingKey<string> InstanceId = new(
        "compliance.export.instance_id", string.Empty, SettingScope.Install, SettingRole.Owner,
        "Instance id written to data-subject export manifests and directory names (letters, digits, dot, dash, underscore). Override only: empty uses the instance id generated at setup, and exports are refused when there is none.",
        validate: value => value.Length <= 64 && value.All(c => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_') ? null : "must be at most 64 letters, digits, dots, dashes or underscores.");

    /// <summary>Every setting of the module.</summary>
    public static IReadOnlyList<SettingDefinition> All { get; } = [OutputDirectory, InstanceId];
}

/// <summary>The module's contribution to the settings registry (doc 03).</summary>
public sealed class ComplianceExportSettingContribution : ISettingContribution
{
    /// <inheritdoc />
    public IReadOnlyList<SettingDefinition> Settings => ComplianceExportSettings.All;
}

/// <summary>
/// Stages an export in a hidden owner-only directory under <see cref="ComplianceExportSettings.OutputDirectory"/> and renames the
/// finished bundle into place, so no partial export is left. On Unix the directories are owner-only.
/// </summary>
public sealed class DirectoryPersonalExportOutput(ISettingStore settings) : IPersonalExportOutput
{
    /// <inheritdoc />
    public async Task<bool> IsConfiguredAsync(CancellationToken ct) =>
        !string.IsNullOrWhiteSpace(await settings.GetAsync(ComplianceExportSettings.OutputDirectory, cancellationToken: ct).ConfigureAwait(false));

    /// <inheritdoc />
    public async Task<string> BeginAsync(string exportName, CancellationToken ct)
    {
        CheckName(exportName);
        var root = await RootAsync(ct).ConfigureAwait(false);
        var work = WorkDirectory(root, exportName);
        if (Directory.Exists(Path.Combine(root, exportName)) || Directory.Exists(work))
            throw new IOException("The export already exists.");
        CreateOwnerOnly(root);
        CreateOwnerOnly(work);
        return Path.Combine(work, exportName);
    }

    /// <inheritdoc />
    public async Task<string> PublishAsync(string exportName, string stagedBundleDirectory, CancellationToken ct)
    {
        CheckName(exportName);
        var root = await RootAsync(ct).ConfigureAwait(false);
        var work = WorkDirectory(root, exportName);
        var staged = Path.GetFullPath(stagedBundleDirectory);
        if (!staged.StartsWith(work + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new InvalidOperationException("The staged bundle is not inside the export's staging area.");
        var target = Path.Combine(root, exportName);
        if (Directory.Exists(target))
            throw new IOException("The export already exists.");
        Directory.Move(staged, target);
        TryDelete(work);
        return exportName;
    }

    /// <inheritdoc />
    public async Task AbortAsync(string exportName)
    {
        // The root is the same setting value BeginAsync read; a changed setting only leaves a hidden partial directory behind.
        var configured = await settings.GetAsync(ComplianceExportSettings.OutputDirectory).ConfigureAwait(false);
        if (!string.IsNullOrWhiteSpace(configured) && exportName.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.'))
            TryDelete(WorkDirectory(Path.GetFullPath(configured), exportName));
    }

    private async Task<string> RootAsync(CancellationToken ct)
    {
        var configured = await settings.GetAsync(ComplianceExportSettings.OutputDirectory, cancellationToken: ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(configured))
            throw new InvalidOperationException("No export output directory is configured.");
        return Path.GetFullPath(configured);
    }

    private static string WorkDirectory(string root, string exportName) => Path.Combine(root, "." + exportName + ".partial");

    private static void CheckName(string exportName)
    {
        if (string.IsNullOrEmpty(exportName) || !exportName.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.') || exportName.StartsWith('.'))
            throw new ArgumentException("The export name is not a safe name.", nameof(exportName));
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
            if (Directory.Exists(directory))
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
