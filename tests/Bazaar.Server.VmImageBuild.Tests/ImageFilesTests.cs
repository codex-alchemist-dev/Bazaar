using System.Diagnostics;
using System.Runtime.Versioning;

namespace Bazaar.Server.VmImageBuild.Tests;

[SupportedOSPlatform("linux")]
[SupportedOSPlatform("macos")]
public sealed class ImageFilesTests : IDisposable
{
    private static readonly string _hash = new('a', 64);
    private readonly string _dir = Directory.CreateTempSubdirectory("vmimagefiles-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    private static LinuxGuestImageSpec Spec(IReadOnlyList<string>? roots = null) =>
        new(2, "0.1.1", _hash, roots ?? LinuxGuestImageFiles.DefaultRoots, 5000, 600);

    private static async Task<(int Exit, string Out, string Err)> RunSh(string script, string workDir, Dictionary<string, string>? env = null)
    {
        var path = Path.Combine(workDir, "run.sh");
        await File.WriteAllTextAsync(path, script);
        var info = new ProcessStartInfo("sh") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        info.ArgumentList.Add(path);
        foreach (var (k, v) in env ?? [])
        {
            info.Environment[k] = v;
        }

        using var process = Process.Start(info)!;
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        return (process.ExitCode, await stdout, await stderr);
    }

    [Fact]
    public void The_spec_refuses_anything_that_could_break_out_of_the_rendered_text()
    {
        Assert.Throws<ArgumentException>(() => LinuxGuestImageFiles.Validate(Spec(["/ok", "/a b"])));
        Assert.Throws<ArgumentException>(() => LinuxGuestImageFiles.Validate(Spec(["/"])));
        Assert.Throws<ArgumentException>(() => LinuxGuestImageFiles.Validate(Spec(["/a//b"])));
        Assert.Throws<ArgumentException>(() => LinuxGuestImageFiles.Validate(Spec(["/a/../b"])));
        Assert.Throws<ArgumentException>(() => LinuxGuestImageFiles.Validate(Spec(["/a/"])));
        Assert.Throws<ArgumentException>(() => LinuxGuestImageFiles.Validate(Spec([])));
        Assert.Throws<ArgumentException>(() => LinuxGuestImageFiles.Validate(Spec() with { GuestAgentSha256 = "ABC" }));
        Assert.Throws<ArgumentException>(() => LinuxGuestImageFiles.Validate(Spec() with { GuestAgentVersion = "1 2" }));
        Assert.Throws<ArgumentException>(() => LinuxGuestImageFiles.Validate(Spec() with { VsockPort = 0 }));
        Assert.Throws<ArgumentException>(() => LinuxGuestImageFiles.Validate(Spec() with { NonceWaitSeconds = 0 }));
        LinuxGuestImageFiles.Validate(Spec());
    }

    [Fact]
    public void The_launcher_starts_the_agent_with_the_nonce_file_and_never_a_nonce_argument()
    {
        var launcher = LinuxGuestImageFiles.RenderLauncher(Spec());
        Assert.Contains("--nonce-file /run/bazaar/nonce --nonce-wait-seconds 600 --tools-socket /run/bazaar/tools.sock", launcher);
        Assert.Contains("--transport vsock --vsock-cid 2 --vsock-port 5000", launcher);
        Assert.Contains("--root /mnt/bazaar/workspace --root /mnt/bazaar/soul --root /var/lib/bazaar --root /run/bazaar/display", launcher);
        Assert.DoesNotContain("--nonce ", launcher);
    }

    [Fact]
    public void The_workspace_mount_is_the_first_root_by_default_and_a_request_order_is_kept()
    {
        Assert.Equal("/mnt/bazaar/workspace", LinuxGuestImageFiles.DefaultRoots[0]);
        var launcher = LinuxGuestImageFiles.RenderLauncher(Spec(["/b", "/a"]));
        Assert.True(launcher.IndexOf("--root /b", StringComparison.Ordinal) < launcher.IndexOf("--root /a", StringComparison.Ordinal));
    }

    [Fact]
    public void Rendering_is_deterministic()
    {
        Assert.Equal(LinuxGuestImageFiles.RenderProvisionScript(Spec()), LinuxGuestImageFiles.RenderProvisionScript(Spec()));
        Assert.Equal(LinuxGuestImageFiles.RenderLauncher(Spec()), LinuxGuestImageFiles.RenderLauncher(Spec()));
    }

    [Fact]
    public void The_unit_restarts_for_ever_and_is_wanted_by_multi_user()
    {
        var unit = LinuxGuestImageFiles.RenderUnit();
        Assert.Contains("Restart=always", unit);
        Assert.Contains("StartLimitIntervalSec=0", unit);
        Assert.Contains("WantedBy=multi-user.target", unit);
        Assert.Contains("ExecStart=/usr/local/libexec/bazaar/guest-agent-launch", unit);
    }

    [Fact]
    public void The_tmpfiles_entry_recreates_the_root_only_run_directories()
    {
        var t = LinuxGuestImageFiles.RenderTmpfiles();
        Assert.Contains("d /run/bazaar 0700 root root -", t);
        Assert.Contains("d /run/bazaar/display 0700 root root -", t);
    }

    [Theory]
    [InlineData("0123456789abcdef0123456789ABCDEF", "01234567-89ab-cdef-0123-456789abcdef")]
    [InlineData("bazaar-0123456789abcdef0123456789abcdef", "01234567-89ab-cdef-0123-456789abcdef")]
    [InlineData("01234567-89ab-cdef-0123-456789abcdef", "01234567-89ab-cdef-0123-456789abcdef")]
    public async Task The_launcher_reads_the_vm_id_in_any_of_its_forms_and_hands_the_agent_a_guid(string raw, string expected)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs a POSIX sh.");
        var idFile = Path.Combine(_dir, "vm-id");
        await File.WriteAllTextAsync(idFile, raw + "\n", TestContext.Current.CancellationToken);
        var script = LinuxGuestImageFiles.RenderLauncher(Spec())
            .Replace(LinuxGuestImageFiles.VmIdPath, idFile, StringComparison.Ordinal)
            .Replace("exec " + LinuxGuestImageFiles.AgentInstallPath, "echo", StringComparison.Ordinal);
        var (exit, output, _) = await RunSh(script, _dir);
        Assert.Equal(0, exit);
        Assert.Contains($"--vm-id {expected} ", output);
    }

    [Theory]
    [InlineData("not-a-vm-id")]
    [InlineData("")]
    [InlineData("0123456789abcdef")]
    public async Task The_launcher_refuses_to_start_without_a_valid_vm_id(string raw)
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs a POSIX sh.");
        var idFile = Path.Combine(_dir, "vm-id");
        await File.WriteAllTextAsync(idFile, raw, TestContext.Current.CancellationToken);
        var script = LinuxGuestImageFiles.RenderLauncher(Spec())
            .Replace(LinuxGuestImageFiles.VmIdPath, idFile, StringComparison.Ordinal)
            .Replace("exec " + LinuxGuestImageFiles.AgentInstallPath, "echo STARTED", StringComparison.Ordinal);
        var (exit, output, error) = await RunSh(script, _dir);
        Assert.Equal(78, exit);
        Assert.DoesNotContain("STARTED", output);
        Assert.Contains("no VM id", error);
    }

    private async Task<(string Root, string Stage)> Stage(bool withQemuGa = true, string? agentContent = null)
    {
        var root = Path.Combine(_dir, "root");
        var stage = Path.Combine(_dir, "stage");
        Directory.CreateDirectory(stage);
        if (withQemuGa)
        {
            Directory.CreateDirectory(Path.Combine(root, "usr/sbin"));
            var qga = Path.Combine(root, "usr/sbin/qemu-ga");
            await File.WriteAllTextAsync(qga, "#!/bin/sh\n");
            File.SetUnixFileMode(qga, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }

        await File.WriteAllTextAsync(Path.Combine(stage, "bazaar-guest-agent"), agentContent ?? "agent-bytes");
        await File.WriteAllTextAsync(Path.Combine(stage, "guest-agent-launch"), LinuxGuestImageFiles.RenderLauncher(Spec()));
        await File.WriteAllTextAsync(Path.Combine(stage, LinuxGuestImageFiles.UnitName), LinuxGuestImageFiles.RenderUnit());
        await File.WriteAllTextAsync(Path.Combine(stage, "bazaar.tmpfiles.conf"), LinuxGuestImageFiles.RenderTmpfiles());
        Directory.CreateDirectory(root);
        return (root, stage);
    }

    private static string HashOf(string text) =>
        Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(text)));

    [Fact]
    public async Task The_provision_script_installs_enables_and_describes_the_agent()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs a POSIX sh.");
        var (root, stage) = await Stage();
        var spec = Spec() with { GuestAgentSha256 = HashOf("agent-bytes") };
        var (exit, _, error) = await RunSh(
            LinuxGuestImageFiles.RenderProvisionScript(spec),
            _dir,
            new() { ["BAZAAR_IMAGE_ROOT"] = root, ["BAZAAR_IMAGE_STAGE"] = stage });

        Assert.True(exit == 0, error);
        Assert.True(File.Exists(Path.Combine(root, "usr/local/lib/bazaar/bazaar-guest-agent")));
        Assert.True(File.GetUnixFileMode(Path.Combine(root, "usr/local/libexec/bazaar/guest-agent-launch")).HasFlag(UnixFileMode.UserExecute));
        Assert.True(File.Exists(Path.Combine(root, "etc/systemd/system/bazaar-guest-agent.service")));
        Assert.True(File.Exists(Path.Combine(root, "etc/tmpfiles.d/bazaar.conf")));
        var link = new FileInfo(Path.Combine(root, "etc/systemd/system/multi-user.target.wants/bazaar-guest-agent.service"));
        Assert.Equal("/etc/systemd/system/bazaar-guest-agent.service", link.LinkTarget);
        Assert.True(Directory.Exists(Path.Combine(root, "mnt/bazaar/workspace")));
        Assert.True(Directory.Exists(Path.Combine(root, "var/lib/bazaar/profile")));
        // The in-VM bazaar command (doc 17): a wrapper that only names the agent's local socket, no secret.
        var command = Path.Combine(root, "usr/local/bin/bazaar");
        Assert.True(File.GetUnixFileMode(command).HasFlag(UnixFileMode.OtherExecute));
        Assert.Equal(
            "#!/bin/sh\nexec /usr/local/lib/bazaar/bazaar-guest-agent command --socket /run/bazaar/tools.sock \"$@\"\n",
            await File.ReadAllTextAsync(command, TestContext.Current.CancellationToken));
        Assert.False(Directory.Exists(stage));
        var manifest = await File.ReadAllTextAsync(Path.Combine(root, "etc/bazaar/image-manifest.json"), TestContext.Current.CancellationToken);
        Assert.Contains(spec.GuestAgentSha256, manifest);
        System.Text.Json.JsonDocument.Parse(manifest).Dispose();
    }

    [Fact]
    public async Task The_provision_script_refuses_an_image_without_the_qemu_guest_agent()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs a POSIX sh.");
        var (root, stage) = await Stage(withQemuGa: false);
        var spec = Spec() with { GuestAgentSha256 = HashOf("agent-bytes") };
        var (exit, _, error) = await RunSh(LinuxGuestImageFiles.RenderProvisionScript(spec), _dir, new() { ["BAZAAR_IMAGE_ROOT"] = root, ["BAZAAR_IMAGE_STAGE"] = stage });
        Assert.NotEqual(0, exit);
        Assert.Contains("qemu-guest-agent", error);
    }

    [Fact]
    public async Task The_provision_script_refuses_a_staged_agent_that_does_not_match_its_hash()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs a POSIX sh.");
        var (root, stage) = await Stage(agentContent: "tampered");
        var spec = Spec() with { GuestAgentSha256 = HashOf("agent-bytes") };
        var (exit, _, error) = await RunSh(LinuxGuestImageFiles.RenderProvisionScript(spec), _dir, new() { ["BAZAAR_IMAGE_ROOT"] = root, ["BAZAAR_IMAGE_STAGE"] = stage });
        Assert.NotEqual(0, exit);
        Assert.Contains("does not match its hash", error);
        Assert.False(File.Exists(Path.Combine(root, "usr/local/lib/bazaar/bazaar-guest-agent")));
    }

    [Fact]
    public void The_spec_refuses_an_unknown_duplicate_or_malformed_tool()
    {
        var ok = new LinuxGuestImageTool("ripgrep", "14.1.1", _hash);
        LinuxGuestImageFiles.Validate(Spec() with { Tools = [ok, new("dotnet", "11.0.100", _hash)] });
        Assert.Throws<ArgumentException>(() => LinuxGuestImageFiles.Validate(Spec() with { Tools = [new("curl", "1", _hash)] }));
        Assert.Throws<ArgumentException>(() => LinuxGuestImageFiles.Validate(Spec() with { Tools = [ok, ok] }));
        Assert.Throws<ArgumentException>(() => LinuxGuestImageFiles.Validate(Spec() with { Tools = [ok with { Version = "1;rm" }] }));
        Assert.Throws<ArgumentException>(() => LinuxGuestImageFiles.Validate(Spec() with { Tools = [ok with { Sha256 = "xyz" }] }));
    }

    [Fact]
    public async Task The_provision_script_installs_pinned_tools_and_links_rg_and_dotnet()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs a POSIX sh and tar.");
        var (root, stage) = await Stage();
        var rgSrc = Path.Combine(_dir, "rgsrc/ripgrep-14.1.1-x86_64-unknown-linux-musl");
        var dnSrc = Path.Combine(_dir, "dnsrc");
        Directory.CreateDirectory(rgSrc);
        Directory.CreateDirectory(dnSrc);
        await File.WriteAllTextAsync(Path.Combine(rgSrc, "rg"), "rg-bytes", TestContext.Current.CancellationToken);
        await File.WriteAllTextAsync(Path.Combine(dnSrc, "dotnet"), "dn-bytes", TestContext.Current.CancellationToken);
        var rgTar = Path.Combine(stage, "tool-ripgrep.tar.gz");
        var dnTar = Path.Combine(stage, "tool-dotnet.tar.gz");
        Assert.Equal(0, (await RunSh($"tar -czf {rgTar} -C {Path.Combine(_dir, "rgsrc")} ripgrep-14.1.1-x86_64-unknown-linux-musl && tar -czf {dnTar} -C {dnSrc} .", _dir)).Exit);
        string Sha(string path) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(File.ReadAllBytes(path)));
        var spec = Spec() with
        {
            GuestAgentSha256 = HashOf("agent-bytes"),
            Tools = [new("ripgrep", "14.1.1", Sha(rgTar)), new("dotnet", "11.0.100", Sha(dnTar))],
        };

        var (exit, _, error) = await RunSh(LinuxGuestImageFiles.RenderProvisionScript(spec), _dir, new() { ["BAZAAR_IMAGE_ROOT"] = root, ["BAZAAR_IMAGE_STAGE"] = stage });

        Assert.True(exit == 0, error);
        Assert.Equal("rg-bytes", await File.ReadAllTextAsync(Path.Combine(root, "opt/bazaar/tools/ripgrep-14.1.1/rg"), TestContext.Current.CancellationToken));
        Assert.Equal("dn-bytes", await File.ReadAllTextAsync(Path.Combine(root, "opt/bazaar/tools/dotnet-11.0.100/dotnet"), TestContext.Current.CancellationToken));
        Assert.Equal("/opt/bazaar/tools/ripgrep-14.1.1/rg", new FileInfo(Path.Combine(root, "usr/local/bin/rg")).LinkTarget);
        Assert.Equal("/opt/bazaar/tools/dotnet-11.0.100/dotnet", new FileInfo(Path.Combine(root, "usr/local/bin/dotnet")).LinkTarget);
    }

    [Fact]
    public async Task The_provision_script_refuses_a_tool_archive_that_does_not_match_its_hash()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "Needs a POSIX sh.");
        var (root, stage) = await Stage();
        await File.WriteAllTextAsync(Path.Combine(stage, "tool-ripgrep.tar.gz"), "tampered", TestContext.Current.CancellationToken);
        var spec = Spec() with { GuestAgentSha256 = HashOf("agent-bytes"), Tools = [new("ripgrep", "14.1.1", _hash)] };
        var (exit, _, error) = await RunSh(LinuxGuestImageFiles.RenderProvisionScript(spec), _dir, new() { ["BAZAAR_IMAGE_ROOT"] = root, ["BAZAAR_IMAGE_STAGE"] = stage });
        Assert.NotEqual(0, exit);
        Assert.Contains("ripgrep archive does not match its hash", error);
    }

    [Fact]
    public void The_script_checks_the_reported_versions_only_in_a_real_image()
    {
        var script = LinuxGuestImageFiles.RenderProvisionScript(Spec() with { Tools = [new("ripgrep", "14.1.1", _hash), new("dotnet", "11.0.100", _hash)] });
        Assert.Contains("if [ -z \"$root\" ]; then case", script);
        Assert.Contains("'ripgrep 14.1.1'*", script);
        Assert.Contains("= '11.0.100'", script);
    }
}
