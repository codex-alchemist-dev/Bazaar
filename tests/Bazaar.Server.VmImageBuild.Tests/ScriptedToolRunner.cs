using Bazaar.Server.VmImageBuild;

namespace Bazaar.Server.VmImageBuild.Tests;

/// <summary>A tool runner that answers qemu-img, virt-customize and virt-cat from a script and records every call.</summary>
internal sealed class ScriptedToolRunner : IImageToolRunner
{
    public List<ImageToolCall> Calls { get; } = [];

    public bool QemuMissing { get; set; }

    public int VirtCustomizeExit { get; set; }

    public string? ManifestOverride { get; set; }

    public async Task<ImageToolResult> RunAsync(ImageToolCall command, TimeSpan timeout, CancellationToken cancellationToken)
    {
        Calls.Add(command);
        var name = Path.GetFileName(command.Program);
        switch (name)
        {
            case "qemu-img":
                if (QemuMissing)
                {
                    return new ImageToolResult(false, -1, string.Empty, string.Empty);
                }

                await File.WriteAllBytesAsync(command.Arguments[^1], [1, 2, 3, 4], cancellationToken);
                return new ImageToolResult(true, 0, string.Empty, string.Empty);
            case "virt-customize":
                return new ImageToolResult(true, VirtCustomizeExit, string.Empty, VirtCustomizeExit == 0 ? string.Empty : "appliance failed");
            case "virt-cat":
                // The provision script writes the agent hash into the manifest; this runner reads it from the staged copy the build made.
                return new ImageToolResult(true, 0, ManifestOverride ?? Manifest, string.Empty);
            default:
                throw new InvalidOperationException($"Unexpected program {name}.");
        }
    }

    public string Manifest { get; set; } = string.Empty;
}
