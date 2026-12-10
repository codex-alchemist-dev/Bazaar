using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Bazaar.Server.VmImageBuild.Abstractions;
using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.Vms.Images;

namespace Bazaar.Server.VmImageBuild;

/// <summary>
/// Builds the Linux golden image for the KVM backend (docs/design/16 "Golden image build", PROPOSED). Steps: check the pinned base image,
/// convert a copy to qcow2, bake the guest agent, launcher, unit and tmpfiles entry in with libguestfs (no boot, so no KVM is needed),
/// read the manifest back, move the image to <c>&lt;image id&gt;.qcow2</c>, seal it with the existing <see cref="GoldenImageSealer"/>, write
/// the seal record and verify with the existing <see cref="GoldenImageVerifier"/>. The base image is never modified, an existing image is
/// never overwritten, and a failed build leaves nothing in the output directory.
/// </summary>
public sealed partial class LinuxKvmImageBuilder : IGuestImageBuilder
{
    private const string _stageDirectoryName = "bazaar-image-stage";

    private readonly IImageToolRunner _runner;
    private readonly VmImageBuildOptions _options;
    private readonly IImageFileSystem _fileSystem;
    private readonly ImageHasher _hasher;
    private readonly GoldenImageSealer _sealer;
    private readonly GoldenImageVerifier _verifier;
    private readonly TimeProvider _clock;

    /// <summary>Creates the builder. The runner is the only way it starts a program.</summary>
    public LinuxKvmImageBuilder(IImageToolRunner runner, VmImageBuildOptions options, IImageFileSystem fileSystem, TimeProvider clock)
    {
        _runner = runner ?? throw new ArgumentNullException(nameof(runner));
        _options = options ?? throw new ArgumentNullException(nameof(options));
        _fileSystem = fileSystem ?? throw new ArgumentNullException(nameof(fileSystem));
        _clock = clock ?? throw new ArgumentNullException(nameof(clock));
        options.Validate();
        _hasher = new ImageHasher(fileSystem);
        _sealer = new GoldenImageSealer(fileSystem, _hasher);
        _verifier = new GoldenImageVerifier(fileSystem, _hasher);
    }

    /// <inheritdoc />
    public VmGuestOs Os => VmGuestOs.Linux;

    /// <inheritdoc />
    public async Task<GuestImageBuildResult> BuildAsync(GuestImageBuildRequest request, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (Check(request) is { } invalid)
        {
            return invalid;
        }

        if (!_fileSystem.FileExists(request.BaseImagePath))
        {
            return new GuestImageBuildResult(GuestImageBuildOutcome.BaseImageMissing, $"The base image '{request.BaseImagePath}' does not exist.");
        }

        if (!_fileSystem.FileExists(request.GuestAgentPath))
        {
            return new GuestImageBuildResult(GuestImageBuildOutcome.GuestAgentMissing, $"The guest agent '{request.GuestAgentPath}' does not exist. Publish it first.");
        }

        foreach (var archive in request.ToolArchives ?? [])
        {
            if (!_fileSystem.FileExists(archive.ArchivePath))
            {
                return new GuestImageBuildResult(GuestImageBuildOutcome.ToolArchiveMissing, $"The {archive.Name} archive '{archive.ArchivePath}' does not exist.");
            }

            var archiveHash = await _hasher.HashFileAsync(archive.ArchivePath, cancellationToken).ConfigureAwait(false);
            if (!string.Equals(archiveHash, archive.Sha256, StringComparison.OrdinalIgnoreCase))
            {
                return new GuestImageBuildResult(GuestImageBuildOutcome.ToolArchiveHashMismatch, $"The {archive.Name} archive has SHA-256 {archiveHash}, the request pins {archive.Sha256.ToLowerInvariant()}.");
            }
        }

        var baseHash = await _hasher.HashFileAsync(request.BaseImagePath, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(baseHash, request.BaseImageSha256, StringComparison.OrdinalIgnoreCase))
        {
            return new GuestImageBuildResult(GuestImageBuildOutcome.BaseImageHashMismatch, $"The base image has SHA-256 {baseHash}, the request pins {request.BaseImageSha256.ToLowerInvariant()}.");
        }

        var agentHash = await _hasher.HashFileAsync(request.GuestAgentPath, cancellationToken).ConfigureAwait(false);
        var id = request.ImageId ?? Guid.NewGuid();
        var finalPath = Path.Combine(request.OutputDirectory, id.ToString("N") + ".qcow2");
        var sealPath = Path.Combine(request.OutputDirectory, id.ToString("N") + ".seal.json");
        if (File.Exists(finalPath) || File.Exists(sealPath))
        {
            return new GuestImageBuildResult(GuestImageBuildOutcome.InvalidRequest, $"Image '{id:N}' already exists in '{request.OutputDirectory}'. A sealed image is never overwritten.");
        }

        Directory.CreateDirectory(request.OutputDirectory);
        var work = Path.Combine(request.OutputDirectory, ".build-" + id.ToString("N"));
        var sealedPlaced = false;
        try
        {
            var spec = new LinuxGuestImageSpec(
                request.Version,
                request.GuestAgentVersion,
                agentHash,
                request.AgentRoots is { Count: > 0 } ? request.AgentRoots : LinuxGuestImageFiles.DefaultRoots,
                _options.VsockPort,
                _options.NonceWaitSeconds,
                (request.ToolArchives ?? []).Select(a => new LinuxGuestImageTool(a.Name, a.Version, a.Sha256.ToLowerInvariant())).ToArray());
            var staged = Stage(work, request.GuestAgentPath, spec, request.ToolArchives ?? []);
            var tempImage = Path.Combine(work, "image.qcow2");

            if (await RunAsync(_options.QemuImgPath, ["convert", "-f", _options.BaseImageFormat, "-O", "qcow2", request.BaseImagePath, tempImage], null, cancellationToken).ConfigureAwait(false) is { } convertFailure)
            {
                return convertFailure;
            }

            var customize = new List<string> { "-a", tempImage };
            var packages = request.Packages ?? [];
            if (packages.Count > 0)
            {
                customize.AddRange(["--install", string.Join(',', packages)]);
            }
            else if (!_options.AllowNetwork)
            {
                customize.Add("--no-network");
            }

            customize.AddRange(["--copy-in", $"{staged}:/tmp", "--run", Path.Combine(work, "provision.sh")]);
            if (await RunAsync(_options.VirtCustomizePath, customize, GuestFsEnvironment(), cancellationToken).ConfigureAwait(false) is { } customizeFailure)
            {
                return customizeFailure;
            }

            if (await CheckManifestAsync(tempImage, spec, cancellationToken).ConfigureAwait(false) is { } manifestFailure)
            {
                return manifestFailure;
            }

            File.Move(tempImage, finalPath);
            sealedPlaced = true;

            var tools = new List<PinnedTool> { new("bazaar-guest-agent", request.GuestAgentVersion), new("base-image-sha256", baseHash) };
            tools.AddRange((request.ToolArchives ?? []).Select(a => new PinnedTool(a.Name, a.Version)));
            tools.AddRange(packages.Select(p => new PinnedTool("package:" + p, "latest-at-build")));
            SealedImage sealedImage;
            try
            {
                sealedImage = await _sealer.SealAsync(new GoldenImageRecipe(GoldenImageOs.Linux, request.Version, request.GuestAgentVersion, tools), finalPath, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                return new GuestImageBuildResult(GuestImageBuildOutcome.SealFailed, $"Sealing '{finalPath}' failed: {ex.GetType().Name}.");
            }

            var record = new ImageSealRecord(
                id,
                "linux",
                request.Version,
                sealedImage.Sha256,
                request.GuestAgentVersion,
                agentHash,
                baseHash,
                Path.GetFileName(finalPath),
                tools.Select(t => new SealedTool(t.Name, t.Version)).ToArray(),
                _clock.GetUtcNow());
            await File.WriteAllTextAsync(sealPath, ImageSealRecordJson.Save(record), new UTF8Encoding(false), cancellationToken).ConfigureAwait(false);

            var verification = await VerifyAsync(sealPath, request.GuestAgentVersion, cancellationToken).ConfigureAwait(false);
            if (!verification.IsSuccess)
            {
                File.Delete(sealPath);
                return verification;
            }

            sealedPlaced = false;
            return new GuestImageBuildResult(GuestImageBuildOutcome.Built, $"Built and verified image {id:N} (version {request.Version}).", finalPath, sealedImage.Sha256, sealPath, id);
        }
        finally
        {
            if (sealedPlaced)
            {
                // A failed build leaves nothing: undo the seal's read-only mark before deleting the half-made image.
                if (File.Exists(finalPath))
                {
                    _fileSystem.SetReadOnly(finalPath, isReadOnly: false);
                    File.Delete(finalPath);
                }
            }

            if (Directory.Exists(work))
            {
                Directory.Delete(work, recursive: true);
            }
        }
    }

    /// <inheritdoc />
    public async Task<GuestImageBuildResult> VerifyAsync(string sealRecordPath, string expectedGuestAgentVersion, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sealRecordPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedGuestAgentVersion);

        ImageSealRecord record;
        try
        {
            record = ImageSealRecordJson.Load(await File.ReadAllTextAsync(sealRecordPath, cancellationToken).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException)
        {
            return Failed($"The seal record '{sealRecordPath}' cannot be read: {ex.GetType().Name}.");
        }

        if (record.ImageFileName != record.ImageId.ToString("N") + ".qcow2" || !string.Equals(record.Os, "linux", StringComparison.Ordinal))
        {
            return Failed($"The seal record '{sealRecordPath}' names an image file that is not '<image id>.qcow2' for Linux.");
        }

        var imagePath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(sealRecordPath))!, record.ImageFileName);
        var sealedImage = new SealedImage(GoldenImageOs.Linux, record.Version, record.Sha256, record.GuestAgentVersion, imagePath);
        var result = await _verifier.VerifyAsync(sealedImage, expectedGuestAgentVersion, cancellationToken).ConfigureAwait(false);
        return result.IsOk
            ? new GuestImageBuildResult(GuestImageBuildOutcome.Verified, result.Message, imagePath, record.Sha256, sealRecordPath, record.ImageId)
            : Failed(result.Message);

        static GuestImageBuildResult Failed(string message) => new(GuestImageBuildOutcome.VerificationFailed, message);
    }

    private GuestImageBuildResult? Check(GuestImageBuildRequest request)
    {
        string? problem = null;
        if (request.Os != VmGuestOs.Linux)
        {
            return new GuestImageBuildResult(GuestImageBuildOutcome.NotSupported, "This builder builds Linux images only.");
        }

        if (request.Version <= 0)
        {
            problem = "The image version must be greater than zero.";
        }
        else if (!Path.IsPathFullyQualified(request.BaseImagePath ?? string.Empty) || !Path.IsPathFullyQualified(request.GuestAgentPath ?? string.Empty) || !Path.IsPathFullyQualified(request.OutputDirectory ?? string.Empty))
        {
            problem = "The base image, guest agent and output directory must be absolute paths.";
        }
        else if (!Sha256Text().IsMatch(request.BaseImageSha256 ?? string.Empty))
        {
            problem = "The base image hash must be 64 hex digits.";
        }
        else if (request.ImageId == Guid.Empty)
        {
            problem = "The image id must not be empty.";
        }
        else if (request.Packages?.Any(p => !LinuxGuestImageFiles.IsSafePackage(p)) == true)
        {
            problem = "A package name is not acceptable.";
        }
        else if (request.AgentRoots?.Any(r => !LinuxGuestImageFiles.IsSafeRoot(r)) == true)
        {
            problem = "An agent root is not a safe absolute path.";
        }
        else if (request.ToolArchives?.Any(a => a is null || !Path.IsPathFullyQualified(a.ArchivePath ?? string.Empty)) == true)
        {
            problem = "A tool archive path must be absolute.";
        }
        else
        {
            try
            {
                LinuxGuestImageFiles.Validate(new LinuxGuestImageSpec(
                    request.Version, request.GuestAgentVersion, new string('0', 64), LinuxGuestImageFiles.DefaultRoots, _options.VsockPort, _options.NonceWaitSeconds,
                    (request.ToolArchives ?? []).Select(a => new LinuxGuestImageTool(a.Name, a.Version, a.Sha256.ToLowerInvariant())).ToArray()));
            }
            catch (ArgumentException ex)
            {
                problem = ex.Message;
            }
        }

        return problem is null ? null : new GuestImageBuildResult(GuestImageBuildOutcome.InvalidRequest, problem);
    }

    private static string Stage(string work, string agentPath, LinuxGuestImageSpec spec, IReadOnlyList<GuestImageToolArchive> archives)
    {
        var stage = Path.Combine(work, _stageDirectoryName);
        Directory.CreateDirectory(stage);
        File.Copy(agentPath, Path.Combine(stage, "bazaar-guest-agent"));
        WriteText(Path.Combine(stage, "guest-agent-launch"), LinuxGuestImageFiles.RenderLauncher(spec));
        foreach (var archive in archives)
        {
            File.Copy(archive.ArchivePath, Path.Combine(stage, new LinuxGuestImageTool(archive.Name, archive.Version, archive.Sha256).StageFileName));
        }

        WriteText(Path.Combine(stage, LinuxGuestImageFiles.UnitName), LinuxGuestImageFiles.RenderUnit());
        WriteText(Path.Combine(stage, "bazaar.tmpfiles.conf"), LinuxGuestImageFiles.RenderTmpfiles());
        WriteText(Path.Combine(work, "provision.sh"), LinuxGuestImageFiles.RenderProvisionScript(spec));
        return stage;

        static void WriteText(string path, string text) => File.WriteAllText(path, text, new UTF8Encoding(false));
    }

    private static Dictionary<string, string> GuestFsEnvironment()
    {
        // Without /dev/kvm the libguestfs appliance falls back to software emulation: slower, same result. No boot of the image is needed.
        var env = new Dictionary<string, string> { ["LIBGUESTFS_BACKEND"] = "direct" };
        if (!File.Exists("/dev/kvm"))
        {
            env["LIBGUESTFS_BACKEND_SETTINGS"] = "force_tcg";
        }

        return env;
    }

    private async Task<GuestImageBuildResult?> RunAsync(string program, IReadOnlyList<string> arguments, IReadOnlyDictionary<string, string>? environment, CancellationToken ct)
    {
        ImageToolResult result;
        try
        {
            result = await _runner.RunAsync(new ImageToolCall(program, arguments, environment), TimeSpan.FromSeconds(_options.ToolTimeoutSeconds), ct).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            return new GuestImageBuildResult(GuestImageBuildOutcome.ToolFailed, ex.Message);
        }

        if (!result.Started)
        {
            return new GuestImageBuildResult(GuestImageBuildOutcome.ToolMissing, $"'{program}' could not be started. Install qemu-utils and libguestfs-tools, or set {VmImageBuildOptions.SectionName}.");
        }

        if (result.ExitCode != 0)
        {
            return new GuestImageBuildResult(GuestImageBuildOutcome.ToolFailed, $"'{Path.GetFileName(program)}' exited with {result.ExitCode.ToString(CultureInfo.InvariantCulture)}: {Trim(result.StandardError)}");
        }

        return null;
    }

    private async Task<GuestImageBuildResult?> CheckManifestAsync(string imagePath, LinuxGuestImageSpec spec, CancellationToken ct)
    {
        ImageToolResult result;
        try
        {
            result = await _runner.RunAsync(
                new ImageToolCall(_options.VirtCatPath, ["-a", imagePath, LinuxGuestImageFiles.ManifestPath], GuestFsEnvironment()),
                TimeSpan.FromSeconds(_options.ToolTimeoutSeconds),
                ct).ConfigureAwait(false);
        }
        catch (TimeoutException ex)
        {
            return new GuestImageBuildResult(GuestImageBuildOutcome.ToolFailed, ex.Message);
        }

        if (!result.Started)
        {
            return new GuestImageBuildResult(GuestImageBuildOutcome.ToolMissing, $"'{_options.VirtCatPath}' could not be started.");
        }

        if (result.ExitCode != 0 || !result.StandardOutput.Contains(spec.GuestAgentSha256, StringComparison.Ordinal))
        {
            return new GuestImageBuildResult(GuestImageBuildOutcome.VerificationFailed, "The image manifest could not be read back from the built image, or it does not name the staged guest agent.");
        }

        return null;
    }

    private static string Trim(string text)
    {
        var trimmed = text.Trim();
        return trimmed.Length <= 500 ? trimmed : trimmed[..500];
    }

    [GeneratedRegex("^[0-9a-fA-F]{64}$")]
    private static partial Regex Sha256Text();
}
