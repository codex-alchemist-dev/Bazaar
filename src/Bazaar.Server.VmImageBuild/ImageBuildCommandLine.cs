using System.Globalization;
using Bazaar.Server.VmImageBuild.Abstractions;
using Bazaar.Server.Vms.Abstractions;
using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.VmImageBuild;

/// <summary>A parsed command: either a build request or a verification, or a usage error.</summary>
public sealed record ImageBuildCommand(GuestImageBuildRequest? Build, string? SealRecordPath, string? GuestAgentVersion, string? Error)
{
    /// <summary>True when the arguments did not make a command.</summary>
    public bool IsError => Error is not null;
}

/// <summary>
/// Parses and runs the command line of <c>tools/Bazaar.VmImageBuild.Cli</c>. Kept in the module so it is tested with the builder; the tool is
/// a thin <c>Main</c>. <c>build</c> makes one sealed, verified image; <c>verify</c> re-checks one from its seal record.
/// </summary>
public static class ImageBuildCommandLine
{
    /// <summary>The usage text.</summary>
    public const string Usage =
        "usage:\n" +
        "  build  --base <disk> --base-sha256 <hex> --agent <binary> --agent-version <v> --out <dir> [--image-version <n>] [--image-id <guid>] [--package <name>]... [--root <path>]... [--tool <name>:<version>:<sha256>:<archive>]...\n" +
        "  verify --seal <image-id.seal.json> --agent-version <v>\n";

    /// <summary>Parses the arguments. Never throws.</summary>
    public static ImageBuildCommand Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Count == 0 || args[0] is not ("build" or "verify"))
        {
            return Fail("The first argument must be build or verify.");
        }

        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var packages = new List<string>();
        var roots = new List<string>();
        var toolArchives = new List<GuestImageToolArchive>();
        for (var i = 1; i < args.Count; i += 2)
        {
            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Count)
            {
                return Fail($"Option '{args[i]}' needs a value.");
            }

            switch (args[i])
            {
                case "--package":
                    packages.Add(args[i + 1]);
                    break;
                case "--tool":
                    var parts = args[i + 1].Split(':', 4);
                    if (parts.Length != 4 || parts.Any(string.IsNullOrWhiteSpace))
                    {
                        return Fail("--tool must be <name>:<version>:<sha256>:<archive path>.");
                    }

                    toolArchives.Add(new GuestImageToolArchive(parts[0], parts[1], parts[3], parts[2]));
                    break;
                case "--root":
                    roots.Add(args[i + 1]);
                    break;
                default:
                    if (!values.TryAdd(args[i], args[i + 1]))
                    {
                        return Fail($"Option '{args[i]}' is given twice.");
                    }

                    break;
            }
        }

        if (args[0] == "verify")
        {
            return Only(values, "--seal", "--agent-version") is { } extra
                ? Fail(extra)
                : new ImageBuildCommand(null, values["--seal"], values["--agent-version"], null);
        }

        if (Only(values, "--base", "--base-sha256", "--agent", "--agent-version", "--out", "--image-version", "--image-id") is { } problem)
        {
            return Fail(problem);
        }

        var version = 1;
        if (values.TryGetValue("--image-version", out var versionText) && (!int.TryParse(versionText, NumberStyles.None, CultureInfo.InvariantCulture, out version) || version <= 0))
        {
            return Fail("--image-version must be a whole number greater than zero.");
        }

        Guid? id = null;
        if (values.TryGetValue("--image-id", out var idText))
        {
            if (!Guid.TryParse(idText, out var parsed) || parsed == Guid.Empty)
            {
                return Fail("--image-id must be a GUID.");
            }

            id = parsed;
        }

        var request = new GuestImageBuildRequest(
            VmGuestOs.Linux,
            version,
            values["--base"],
            values["--base-sha256"],
            values["--agent"],
            values["--agent-version"],
            values["--out"],
            id,
            packages,
            roots.Count == 0 ? null : roots,
            toolArchives.Count == 0 ? null : toolArchives);
        return new ImageBuildCommand(request, null, null, null);

        static ImageBuildCommand Fail(string error) => new(null, null, null, error);

        static string? Only(Dictionary<string, string> given, params string[] allowed)
        {
            foreach (var key in given.Keys)
            {
                if (!allowed.Contains(key, StringComparer.Ordinal))
                {
                    return $"Unknown option '{key}'.";
                }
            }

            var required = allowed.Where(a => a is not ("--image-version" or "--image-id"));
            return required.FirstOrDefault(r => !given.ContainsKey(r)) is { } missing ? $"{missing} is required." : null;
        }
    }

    /// <summary>Runs a parsed command and prints the result. Returns 0 on success, 1 on a failed build or verification, 2 on a usage error.</summary>
    public static async Task<int> RunAsync(IReadOnlyList<string> args, IGuestImageBuilder builder, TextWriter output, TextWriter error, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(builder);
        var command = Parse(args);
        if (command.IsError)
        {
            error.WriteLine(command.Error);
            error.Write(Usage);
            return 2;
        }

        var result = command.Build is { } build
            ? await builder.BuildAsync(build, cancellationToken).ConfigureAwait(false)
            : await builder.VerifyAsync(command.SealRecordPath!, command.GuestAgentVersion!, cancellationToken).ConfigureAwait(false);

        (result.IsSuccess ? output : error).WriteLine($"{result.Outcome}: {result.Message}");
        if (result.IsSuccess)
        {
            output.WriteLine($"image: {result.ImagePath}");
            output.WriteLine($"sha256: {result.Sha256}");
            output.WriteLine($"seal: {result.SealRecordPath}");
        }

        return result.IsSuccess ? 0 : 1;
    }

    /// <summary>Builds the Linux builder from configuration, for the tool's <c>Main</c>.</summary>
    public static LinuxKvmImageBuilder CreateLinuxBuilder(IConfiguration configuration) =>
        new(new ProcessImageToolRunner(), VmImageBuildOptions.Bind(configuration), new Bazaar.Server.Vms.Images.PhysicalImageFileSystem(), TimeProvider.System);
}
