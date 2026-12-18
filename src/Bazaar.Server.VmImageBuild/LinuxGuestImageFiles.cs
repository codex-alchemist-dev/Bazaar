using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Bazaar.Server.VmImageBuild;

/// <summary>A tool archive staged for install: name (<c>ripgrep</c> or <c>dotnet</c>), exact version and the archive's SHA-256.</summary>
public sealed record LinuxGuestImageTool(string Name, string Version, string Sha256)
{
    /// <summary>The file name the archive has in the stage directory.</summary>
    public string StageFileName => "tool-" + Name + ".tar.gz";
}

/// <summary>What the Linux guest image carries besides the agent binary, as inputs to rendering.</summary>
/// <param name="Version">The recipe version N of the image.</param>
/// <param name="GuestAgentVersion">The agent's reported version.</param>
/// <param name="GuestAgentSha256">Lower-case SHA-256 of the agent binary; the provision script refuses a staged file that differs.</param>
/// <param name="Roots">The agent's allowed roots (absolute, safe).</param>
/// <param name="VsockPort">The host vsock port the agent dials.</param>
/// <param name="NonceWaitSeconds">How long the agent waits for its nonce file after boot.</param>
/// <param name="Tools">Pinned tool archives to install; null or empty installs none.</param>
public sealed record LinuxGuestImageSpec(int Version, string GuestAgentVersion, string GuestAgentSha256, IReadOnlyList<string> Roots, uint VsockPort, int NonceWaitSeconds, IReadOnlyList<LinuxGuestImageTool>? Tools = null);

/// <summary>
/// Renders the files baked into the Linux guest image (docs/design/16 "Golden image build", PROPOSED): the systemd unit, the launcher that
/// finds the VM id and starts the agent, the tmpfiles entry that recreates <c>/run/bazaar</c> at every boot, and the provision script
/// that installs them. Output is deterministic text for a given spec; nothing here runs a process.
/// </summary>
public static partial class LinuxGuestImageFiles
{
    /// <summary>The agent roots the image allows when the request names none. The workspace mount is FIRST because the agent resolves relative paths against its first root (doc 17 "Guest ports bound by Bazaar.Server.Coding.GuestHost"); then the Soul mount, the guest profile folder (strictly inside <c>/var/lib/bazaar</c>), and the display directory (doc 59).</summary>
    public static IReadOnlyList<string> DefaultRoots { get; } = ["/mnt/bazaar/workspace", "/mnt/bazaar/soul", "/var/lib/bazaar", "/run/bazaar/display"];

    /// <summary>Tool name for ripgrep (installs <c>rg</c> in <c>/usr/local/bin</c>).</summary>
    public const string ToolRipgrep = "ripgrep";

    /// <summary>Tool name for the .NET SDK (installs <c>dotnet</c> in <c>/usr/local/bin</c>).</summary>
    public const string ToolDotnet = "dotnet";

    /// <summary>Where the agent binary is installed.</summary>
    public const string AgentInstallPath = "/usr/local/lib/bazaar/bazaar-guest-agent";

    /// <summary>Where the launcher is installed.</summary>
    public const string LauncherInstallPath = "/usr/local/libexec/bazaar/guest-agent-launch";

    /// <summary>The unit name.</summary>
    public const string UnitName = "bazaar-guest-agent.service";

    /// <summary>The manifest the provision script writes into the image; the build reads it back after sealing.</summary>
    public const string ManifestPath = "/etc/bazaar/image-manifest.json";

    /// <summary>The file the host's nonce delivery writes (doc 16 "Guest nonce").</summary>
    public const string NoncePath = "/run/bazaar/nonce";

    /// <summary>The socket the agent opens for the in-VM <c>bazaar</c> command (doc 17 "In-VM bazaar command"); <c>/run/bazaar</c> is root-only.</summary>
    public const string ToolsSocketPath = "/run/bazaar/tools.sock";

    /// <summary>Where the <c>bazaar</c> command wrapper is installed. It runs the agent binary's <c>command</c> mode against <see cref="ToolsSocketPath"/>.</summary>
    public const string CommandInstallPath = "/usr/local/bin/bazaar";

    /// <summary>The file a delivery may write the VM id to; when it is absent the launcher reads the SMBIOS system serial.</summary>
    public const string VmIdPath = "/run/bazaar/vm-id";

    /// <summary>True for an absolute path made of letters, digits, dot, dash, underscore and single slashes, with no <c>..</c> segment and not the file system root.</summary>
    public static bool IsSafeRoot(string? path) => path is not null && path.Length > 1 && SafePath().IsMatch(path) && !path.EndsWith('/') && !path.Contains("//", StringComparison.Ordinal) && !path.Split('/').Contains("..");

    /// <summary>True for a Debian-style package name.</summary>
    public static bool IsSafePackage(string? name) => name is not null && PackageName().IsMatch(name);

    /// <summary>Throws <see cref="ArgumentException"/> when the spec holds anything that could break out of the rendered text.</summary>
    public static void Validate(LinuxGuestImageSpec spec)
    {
        ArgumentNullException.ThrowIfNull(spec);
        if (spec.Version <= 0)
        {
            throw new ArgumentException("The image version must be greater than zero.", nameof(spec));
        }

        if (!VersionText().IsMatch(spec.GuestAgentVersion ?? string.Empty))
        {
            throw new ArgumentException("The guest agent version must be letters, digits, dots, dashes and plus signs.", nameof(spec));
        }

        if (!Sha256Text().IsMatch(spec.GuestAgentSha256 ?? string.Empty))
        {
            throw new ArgumentException("The guest agent hash must be 64 lower-case hex digits.", nameof(spec));
        }

        if (spec.Roots is null || spec.Roots.Count == 0 || spec.Roots.Any(r => !IsSafeRoot(r)))
        {
            throw new ArgumentException("Every agent root must be a safe absolute path, and at least one is needed.", nameof(spec));
        }

        if (spec.VsockPort == 0 || spec.NonceWaitSeconds is < 1 or > 3600)
        {
            throw new ArgumentException("The vsock port or the nonce wait is out of range.", nameof(spec));
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tool in spec.Tools ?? [])
        {
            if (tool.Name is not (ToolRipgrep or ToolDotnet) || !seen.Add(tool.Name))
            {
                throw new ArgumentException($"Tool '{tool.Name}' is unknown or listed twice (known: {ToolRipgrep}, {ToolDotnet}).", nameof(spec));
            }

            if (!VersionText().IsMatch(tool.Version ?? string.Empty) || !Sha256Text().IsMatch(tool.Sha256 ?? string.Empty))
            {
                throw new ArgumentException($"Tool '{tool.Name}' needs a safe version and a 64 lower-case hex hash.", nameof(spec));
            }
        }
    }

    /// <summary>The systemd unit. It restarts the agent for ever: a lost channel cannot reopen without a restart (doc 16 gap), and the launcher waits for the nonce.</summary>
    public static string RenderUnit()
    {
        var sb = new StringBuilder();
        sb.Append("# Generated by Bazaar.Server.VmImageBuild. Do not edit in the guest.\n");
        sb.Append("[Unit]\n");
        sb.Append("Description=Bazaar guest agent\n");
        sb.Append("After=local-fs.target\n");
        sb.Append("StartLimitIntervalSec=0\n\n");
        sb.Append("[Service]\n");
        sb.Append("Type=simple\n");
        sb.Append(CultureInfo.InvariantCulture, $"ExecStart={LauncherInstallPath}\n");
        sb.Append("Restart=always\n");
        sb.Append("RestartSec=5\n\n");
        sb.Append("[Install]\n");
        sb.Append("WantedBy=multi-user.target\n");
        return sb.ToString();
    }

    /// <summary>The tmpfiles entry: <c>/run</c> is a tmpfs, so the nonce directory and the display directory are recreated at every boot, root-only.</summary>
    public static string RenderTmpfiles() =>
        "# Generated by Bazaar.Server.VmImageBuild.\n" +
        "d /run/bazaar 0700 root root -\n" +
        "d /run/bazaar/display 0700 root root -\n";

    /// <summary>The launcher. It never takes the nonce on the command line (it is visible to every process): it passes <c>--nonce-file</c>.</summary>
    public static string RenderLauncher(LinuxGuestImageSpec spec)
    {
        Validate(spec);
        var sb = new StringBuilder();
        sb.Append("#!/bin/sh\n");
        sb.Append("# Generated by Bazaar.Server.VmImageBuild. Finds this VM's id and starts the guest agent.\n");
        sb.Append("set -eu\n");
        sb.Append("raw=''\n");
        sb.Append(CultureInfo.InvariantCulture, $"if [ -r {VmIdPath} ]; then raw=$(cat {VmIdPath}); elif [ -r /sys/class/dmi/id/product_serial ]; then raw=$(cat /sys/class/dmi/id/product_serial); fi\n");
        sb.Append("raw=${raw#bazaar-}\n");
        sb.Append("hex=$(printf '%s' \"$raw\" | tr -d '\\n-' | tr 'A-F' 'a-f')\n");
        sb.Append("case \"$hex\" in\n");
        sb.Append("  *[!0-9a-f]*) hex='' ;;\n");
        sb.Append("esac\n");
        sb.Append("if [ \"${#hex}\" -ne 32 ]; then\n");
        sb.Append(CultureInfo.InvariantCulture, $"  echo 'bazaar-guest-agent: no VM id ({VmIdPath} or the SMBIOS serial must hold the VM id)' >&2\n");
        sb.Append("  exit 78\n");
        sb.Append("fi\n");
        sb.Append("id=$(printf '%s' \"$hex\" | sed -E 's/^(.{8})(.{4})(.{4})(.{4})(.{12})$/\\1-\\2-\\3-\\4-\\5/')\n");
        sb.Append(CultureInfo.InvariantCulture, $"exec {AgentInstallPath} --transport vsock --vsock-cid 2 --vsock-port {spec.VsockPort} --vm-id \"$id\" --nonce-file {NoncePath} --nonce-wait-seconds {spec.NonceWaitSeconds} --tools-socket {ToolsSocketPath}");
        foreach (var root in spec.Roots)
        {
            sb.Append(CultureInfo.InvariantCulture, $" --root {root}");
        }

        sb.Append('\n');
        return sb.ToString();
    }

    /// <summary>
    /// The provision script, run once as root by <c>virt-customize --run</c>. <c>BAZAAR_IMAGE_ROOT</c> (default empty) prefixes every
    /// installed path and <c>BAZAAR_IMAGE_STAGE</c> names the staged files, so the same script runs in a scratch directory in tests.
    /// It enables the unit by symlink (no systemctl, so it works offline), fails when the QEMU guest agent is missing, and writes the manifest.
    /// </summary>
    public static string RenderProvisionScript(LinuxGuestImageSpec spec)
    {
        Validate(spec);
        var sb = new StringBuilder();
        sb.Append("#!/bin/sh\n");
        sb.Append("# Generated by Bazaar.Server.VmImageBuild. Installs the Bazaar guest agent into a Linux image; run once as root.\n");
        sb.Append("set -eu\n");
        sb.Append("root=\"${BAZAAR_IMAGE_ROOT:-}\"\n");
        sb.Append("stage=\"${BAZAAR_IMAGE_STAGE:-/tmp/bazaar-image-stage}\"\n\n");
        sb.Append(CultureInfo.InvariantCulture, $"echo '{spec.GuestAgentSha256}  '\"$stage/bazaar-guest-agent\" | sha256sum -c - >/dev/null || {{ echo 'staged guest agent does not match its hash' >&2; exit 1; }}\n");
        sb.Append("if [ ! -x \"$root/usr/sbin/qemu-ga\" ] && [ ! -x \"$root/usr/bin/qemu-ga\" ]; then echo 'the image has no qemu-guest-agent; the host delivers the nonce through it' >&2; exit 1; fi\n\n");
        sb.Append("install -d -m 0755 \"$root/usr/local/lib/bazaar\" \"$root/usr/local/libexec/bazaar\" \"$root/etc/bazaar\" \"$root/etc/tmpfiles.d\" \"$root/etc/systemd/system/multi-user.target.wants\"\n");
        sb.Append(CultureInfo.InvariantCulture, $"install -m 0755 \"$stage/bazaar-guest-agent\" \"$root{AgentInstallPath}\"\n");
        sb.Append(CultureInfo.InvariantCulture, $"install -m 0755 \"$stage/guest-agent-launch\" \"$root{LauncherInstallPath}\"\n");
        sb.Append(CultureInfo.InvariantCulture, $"install -m 0644 \"$stage/{UnitName}\" \"$root/etc/systemd/system/{UnitName}\"\n");
        sb.Append("install -m 0644 \"$stage/bazaar.tmpfiles.conf\" \"$root/etc/tmpfiles.d/bazaar.conf\"\n");
        sb.Append(CultureInfo.InvariantCulture, $"ln -sf /etc/systemd/system/{UnitName} \"$root/etc/systemd/system/multi-user.target.wants/{UnitName}\"\n");
        // The in-VM bazaar command: a wrapper over the agent binary, holding no secret (doc 17 "In-VM bazaar command").
        sb.Append("install -d -m 0755 \"$root/usr/local/bin\"\n");
        sb.Append(CultureInfo.InvariantCulture, $"printf '#!/bin/sh\\nexec {AgentInstallPath} command --socket {ToolsSocketPath} \"$@\"\\n' > \"$root{CommandInstallPath}\"\n");
        sb.Append(CultureInfo.InvariantCulture, $"chmod 0755 \"$root{CommandInstallPath}\"\n");
        foreach (var path in spec.Roots.Where(r => !r.StartsWith("/run/", StringComparison.Ordinal)))
        {
            sb.Append(CultureInfo.InvariantCulture, $"install -d -m 0755 \"$root{path}\"\n");
        }

        foreach (var tool in spec.Tools ?? [])
        {
            AppendTool(sb, tool);
        }

        sb.Append("install -d -m 0755 \"$root/mnt/bazaar/soul\" \"$root/mnt/bazaar/workspace\" \"$root/var/lib/bazaar/profile\"\n");
        sb.Append("printf '{\\n  \"imageVersion\": %s,\\n  \"guestAgentVersion\": \"%s\",\\n  \"guestAgentSha256\": \"%s\"\\n}\\n' ");
        sb.Append(CultureInfo.InvariantCulture, $"{spec.Version} '{spec.GuestAgentVersion}' '{spec.GuestAgentSha256}' > \"$root{ManifestPath}\"\n");
        sb.Append("chmod 0644 \"$root" + ManifestPath + "\"\n");
        sb.Append("rm -rf \"$stage\"\n");
        return sb.ToString();
    }

    private static void AppendTool(StringBuilder sb, LinuxGuestImageTool tool)
    {
        var dir = $"/opt/bazaar/tools/{tool.Name}-{tool.Version}";
        var isRipgrep = tool.Name == ToolRipgrep;
        sb.Append(CultureInfo.InvariantCulture, $"echo '{tool.Sha256}  '\"$stage/{tool.StageFileName}\" | sha256sum -c - >/dev/null || {{ echo 'staged {tool.Name} archive does not match its hash' >&2; exit 1; }}\n");
        sb.Append(CultureInfo.InvariantCulture, $"install -d -m 0755 \"$root{dir}\" \"$root/usr/local/bin\"\n");
        sb.Append(CultureInfo.InvariantCulture, $"tar -xzf \"$stage/{tool.StageFileName}\" -C \"$root{dir}\"{(isRipgrep ? " --strip-components=1" : string.Empty)}\n");
        var program = isRipgrep ? "rg" : "dotnet";
        sb.Append(CultureInfo.InvariantCulture, $"ln -sf {dir}/{program} \"$root/usr/local/bin/{program}\"\n");

        // Run the installed program only in the real image (empty root): the version it reports must be the pinned one.
        var check = isRipgrep
            ? $"case \"$(/usr/local/bin/rg --version | head -n 1)\" in 'ripgrep {tool.Version}'*) ;; *) echo 'rg does not report {tool.Version}' >&2; exit 1 ;; esac"
            : $"[ \"$(DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=1 DOTNET_NOLOGO=1 DOTNET_CLI_HOME=/tmp /usr/local/bin/dotnet --version)\" = '{tool.Version}' ] || {{ echo 'dotnet does not report {tool.Version}' >&2; exit 1; }}";
        sb.Append(CultureInfo.InvariantCulture, $"if [ -z \"$root\" ]; then {check}; fi\n");
    }

    [GeneratedRegex(@"^/[A-Za-z0-9._/-]+$")]
    private static partial Regex SafePath();

    [GeneratedRegex(@"^[a-z0-9][a-z0-9.+-]{0,63}$")]
    private static partial Regex PackageName();

    [GeneratedRegex(@"^[A-Za-z0-9][A-Za-z0-9.+-]{0,63}$")]
    private static partial Regex VersionText();

    [GeneratedRegex(@"^[0-9a-f]{64}$")]
    private static partial Regex Sha256Text();
}
