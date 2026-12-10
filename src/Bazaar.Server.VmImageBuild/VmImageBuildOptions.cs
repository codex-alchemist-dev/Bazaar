using Microsoft.Extensions.Configuration;

namespace Bazaar.Server.VmImageBuild;

/// <summary>
/// Operator settings for the image builder (section <c>Bazaar:VmImageBuild</c>, docs/design/16 "Golden image build", PROPOSED). Every
/// value has a safe shipped default. Tool settings are program names or absolute paths, never shell text.
/// </summary>
public sealed record VmImageBuildOptions
{
    /// <summary>The configuration section.</summary>
    public const string SectionName = "Bazaar:VmImageBuild";

    /// <summary>The qemu-img program. Default <c>qemu-img</c>.</summary>
    public string QemuImgPath { get; init; } = "qemu-img";

    /// <summary>The libguestfs customisation program. Default <c>virt-customize</c>.</summary>
    public string VirtCustomizePath { get; init; } = "virt-customize";

    /// <summary>The libguestfs file reader used to check the finished image. Default <c>virt-cat</c>.</summary>
    public string VirtCatPath { get; init; } = "virt-cat";

    /// <summary>The disk format of the operator's base image: <c>qcow2</c> (default) or <c>raw</c>. Never probed, so a hostile header cannot choose it.</summary>
    public string BaseImageFormat { get; init; } = "qcow2";

    /// <summary>Whether the libguestfs appliance may use the network (for <c>Packages</c>). Default false.</summary>
    public bool AllowNetwork { get; init; }

    /// <summary>Wall-clock limit for one external tool, in seconds (1 to 7200). Default 1800.</summary>
    public int ToolTimeoutSeconds { get; init; } = 1800;

    /// <summary>How long the guest agent waits for its nonce file after boot, in seconds (1 to 3600). Default 600.</summary>
    public int NonceWaitSeconds { get; init; } = 600;

    /// <summary>The vsock port the guest agent dials on the host (CID 2). Default 5000, the transport's default port.</summary>
    public uint VsockPort { get; init; } = 5000;

    /// <summary>
    /// Whether the host registers the sealed images in <see cref="ImageDirectory"/> as <c>golden_image</c> rows at start (doc 16, "Golden image
    /// build"). Default false: a Ready row makes every later hire provision a KVM VM, so the operator opts in. Each image is verified first.
    /// </summary>
    public bool RegisterSealedImages { get; init; }

    /// <summary>The directory holding sealed images and their seal records. Defaults to the KVM backend's <c>Bazaar:Vms:Kvm:ImageDirectory</c>.</summary>
    public string? ImageDirectory { get; init; }

    /// <summary>Binds the section; an invalid value throws so a bad setting stops the host at start.</summary>
    public static VmImageBuildOptions Bind(IConfiguration configuration)
    {
        ArgumentNullException.ThrowIfNull(configuration);
        var section = configuration.GetSection(SectionName);
        var defaults = new VmImageBuildOptions();
        var options = new VmImageBuildOptions
        {
            QemuImgPath = section["QemuImgPath"] ?? defaults.QemuImgPath,
            VirtCustomizePath = section["VirtCustomizePath"] ?? defaults.VirtCustomizePath,
            VirtCatPath = section["VirtCatPath"] ?? defaults.VirtCatPath,
            BaseImageFormat = section["BaseImageFormat"] ?? defaults.BaseImageFormat,
            AllowNetwork = section.GetValue("AllowNetwork", defaults.AllowNetwork),
            ToolTimeoutSeconds = section.GetValue("ToolTimeoutSeconds", defaults.ToolTimeoutSeconds),
            NonceWaitSeconds = section.GetValue("NonceWaitSeconds", defaults.NonceWaitSeconds),
            VsockPort = section.GetValue("VsockPort", defaults.VsockPort),
            RegisterSealedImages = section.GetValue("RegisterSealedImages", defaults.RegisterSealedImages),
            ImageDirectory = section["ImageDirectory"] ?? configuration["Bazaar:Vms:Kvm:ImageDirectory"],
        };
        options.Validate();
        return options;
    }

    /// <summary>Throws <see cref="ArgumentException"/> for a value outside its documented range.</summary>
    public void Validate()
    {
        foreach (var (name, value) in new[] { ("QemuImgPath", QemuImgPath), ("VirtCustomizePath", VirtCustomizePath), ("VirtCatPath", VirtCatPath) })
        {
            if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl) || value.Contains(' ', StringComparison.Ordinal))
            {
                throw new ArgumentException($"{SectionName}:{name} must be a program name or path without spaces or control characters.");
            }
        }

        if (BaseImageFormat is not ("qcow2" or "raw"))
        {
            throw new ArgumentException($"{SectionName}:BaseImageFormat must be qcow2 or raw.");
        }

        if (ToolTimeoutSeconds is < 1 or > 7200)
        {
            throw new ArgumentException($"{SectionName}:ToolTimeoutSeconds must be from 1 to 7200.");
        }

        if (NonceWaitSeconds is < 1 or > 3600)
        {
            throw new ArgumentException($"{SectionName}:NonceWaitSeconds must be from 1 to 3600.");
        }

        if (VsockPort == 0)
        {
            throw new ArgumentException($"{SectionName}:VsockPort must be greater than zero.");
        }
    }
}
