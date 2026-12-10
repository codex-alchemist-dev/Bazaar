using System.Security.Cryptography;
using Bazaar.Server.VmImageBuild.Abstractions;
using Bazaar.Server.Vms.Abstractions;
using Bazaar.Server.Vms.Images;
using Microsoft.Extensions.Time.Testing;

namespace Bazaar.Server.VmImageBuild.Tests;

public sealed class BuilderTests : IDisposable
{
    private readonly string _dir = Directory.CreateTempSubdirectory("vmimage-").FullName;
    private readonly ScriptedToolRunner _runner = new();
    private readonly string _basePath;
    private readonly string _agentPath;
    private readonly string _baseHash;
    private readonly string _agentHash;

    public BuilderTests()
    {
        _basePath = Path.Combine(_dir, "base.qcow2");
        _agentPath = Path.Combine(_dir, "agent");
        File.WriteAllBytes(_basePath, [9, 9, 9]);
        File.WriteAllBytes(_agentPath, [7, 7, 7, 7]);
        _baseHash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(_basePath)));
        _agentHash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(_agentPath)));
        _runner.Manifest = $"{{\"guestAgentSha256\": \"{_agentHash}\"}}";
    }

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(_dir, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }

        Directory.Delete(_dir, recursive: true);
    }

    private LinuxKvmImageBuilder Builder() =>
        new(_runner, new VmImageBuildOptions(), new PhysicalImageFileSystem(), new FakeTimeProvider());

    private GuestImageBuildRequest Request(Action<List<string>>? packages = null, Guid? id = null)
    {
        var list = new List<string>();
        packages?.Invoke(list);
        return new GuestImageBuildRequest(
            VmGuestOs.Linux, 3, _basePath, _baseHash, _agentPath, "0.1.1", Path.Combine(_dir, "out"), id ?? Guid.NewGuid(), list);
    }

    [Fact]
    public async Task Builds_seals_and_verifies_an_image()
    {
        var request = Request();
        var result = await Builder().BuildAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(GuestImageBuildOutcome.Built, result.Outcome);
        Assert.Equal(Path.Combine(request.OutputDirectory, request.ImageId!.Value.ToString("N") + ".qcow2"), result.ImagePath);
        Assert.True(new PhysicalImageFileSystem().IsReadOnly(result.ImagePath!));
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(result.ImagePath!))), result.Sha256);

        var record = ImageSealRecordJson.Load(await File.ReadAllTextAsync(result.SealRecordPath!, TestContext.Current.CancellationToken));
        Assert.Equal(3, record.Version);
        Assert.Equal(_agentHash, record.GuestAgentSha256);
        Assert.Equal(_baseHash, record.BaseImageSha256);
        Assert.Contains(record.PinnedTools, t => t.Name == "bazaar-guest-agent" && t.Version == "0.1.1");

        // Nothing but the sealed image and its record is left in the output directory.
        Assert.Equal(2, Directory.GetFileSystemEntries(request.OutputDirectory).Length);
        Assert.Equal(["convert", "-f", "qcow2", "-O", "qcow2"], _runner.Calls[0].Arguments.Take(5));
        var customize = _runner.Calls[1];
        Assert.Contains("--no-network", customize.Arguments);
        Assert.Contains("--run", customize.Arguments);
    }

    [Fact]
    public async Task The_base_image_is_never_modified()
    {
        await Builder().BuildAsync(Request(), TestContext.Current.CancellationToken);
        Assert.Equal(_baseHash, Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(_basePath))));
        Assert.DoesNotContain(_runner.Calls, c => c.Arguments.Contains(_basePath) && c.Program.EndsWith("virt-customize", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Packages_turn_the_network_option_off_the_default_and_install_them()
    {
        await Builder().BuildAsync(Request(p => p.AddRange(["qemu-guest-agent", "git"])), TestContext.Current.CancellationToken);
        var customize = _runner.Calls[1].Arguments;
        Assert.DoesNotContain("--no-network", customize);
        Assert.Equal("qemu-guest-agent,git", customize[customize.ToList().IndexOf("--install") + 1]);
    }

    [Fact]
    public async Task A_base_image_with_the_wrong_hash_is_refused_before_any_tool_runs()
    {
        var request = Request() with { BaseImageSha256 = new string('a', 64) };
        var result = await Builder().BuildAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(GuestImageBuildOutcome.BaseImageHashMismatch, result.Outcome);
        Assert.Empty(_runner.Calls);
        Assert.False(Directory.Exists(request.OutputDirectory));
    }

    [Fact]
    public async Task A_missing_base_image_or_agent_is_reported()
    {
        var noBase = await Builder().BuildAsync(Request() with { BaseImagePath = Path.Combine(_dir, "none") }, TestContext.Current.CancellationToken);
        var noAgent = await Builder().BuildAsync(Request() with { GuestAgentPath = Path.Combine(_dir, "none") }, TestContext.Current.CancellationToken);
        Assert.Equal(GuestImageBuildOutcome.BaseImageMissing, noBase.Outcome);
        Assert.Equal(GuestImageBuildOutcome.GuestAgentMissing, noAgent.Outcome);
    }

    [Fact]
    public async Task Tool_archives_are_hash_checked_on_the_host_then_staged_and_pinned()
    {
        var archive = Path.Combine(_dir, "rg.tar.gz");
        await File.WriteAllBytesAsync(archive, [5, 5, 5], TestContext.Current.CancellationToken);
        var hash = Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(archive)));
        var request = Request() with { ToolArchives = [new GuestImageToolArchive("ripgrep", "14.1.1", archive, hash)] };

        var result = await Builder().BuildAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(GuestImageBuildOutcome.Built, result.Outcome);
        var record = ImageSealRecordJson.Load(await File.ReadAllTextAsync(result.SealRecordPath!, TestContext.Current.CancellationToken));
        Assert.Contains(record.PinnedTools, t => t.Name == "ripgrep" && t.Version == "14.1.1");
    }

    [Fact]
    public async Task A_tool_archive_with_the_wrong_hash_or_missing_stops_the_build_before_any_tool_runs()
    {
        var archive = Path.Combine(_dir, "rg.tar.gz");
        await File.WriteAllBytesAsync(archive, [5, 5, 5], TestContext.Current.CancellationToken);
        var bad = await Builder().BuildAsync(Request() with { ToolArchives = [new("ripgrep", "14.1.1", archive, new string('b', 64))] }, TestContext.Current.CancellationToken);
        var missing = await Builder().BuildAsync(Request() with { ToolArchives = [new("dotnet", "11.0.100", Path.Combine(_dir, "none"), new string('b', 64))] }, TestContext.Current.CancellationToken);
        var unknown = await Builder().BuildAsync(Request() with { ToolArchives = [new("curl", "1", archive, new string('b', 64))] }, TestContext.Current.CancellationToken);
        Assert.Equal(GuestImageBuildOutcome.ToolArchiveHashMismatch, bad.Outcome);
        Assert.Equal(GuestImageBuildOutcome.ToolArchiveMissing, missing.Outcome);
        Assert.Equal(GuestImageBuildOutcome.InvalidRequest, unknown.Outcome);
        Assert.Empty(_runner.Calls);
    }

    [Fact]
    public async Task A_missing_program_is_reported_and_leaves_nothing()
    {
        _runner.QemuMissing = true;
        var request = Request();
        var result = await Builder().BuildAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(GuestImageBuildOutcome.ToolMissing, result.Outcome);
        Assert.Empty(Directory.GetFileSystemEntries(request.OutputDirectory));
    }

    [Fact]
    public async Task A_failed_customisation_leaves_nothing_and_reports_the_program_output()
    {
        _runner.VirtCustomizeExit = 1;
        var request = Request();
        var result = await Builder().BuildAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(GuestImageBuildOutcome.ToolFailed, result.Outcome);
        Assert.Contains("appliance failed", result.Message);
        Assert.Empty(Directory.GetFileSystemEntries(request.OutputDirectory));
    }

    [Fact]
    public async Task A_manifest_that_does_not_name_the_agent_fails_verification_and_leaves_nothing()
    {
        _runner.ManifestOverride = "{}";
        var request = Request();
        var result = await Builder().BuildAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(GuestImageBuildOutcome.VerificationFailed, result.Outcome);
        Assert.Empty(Directory.GetFileSystemEntries(request.OutputDirectory));
    }

    [Fact]
    public async Task An_existing_image_is_never_overwritten()
    {
        var request = Request();
        Assert.True((await Builder().BuildAsync(request, TestContext.Current.CancellationToken)).IsSuccess);
        var again = await Builder().BuildAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(GuestImageBuildOutcome.InvalidRequest, again.Outcome);
    }

    [Theory]
    [InlineData("package")]
    [InlineData("root")]
    [InlineData("hash")]
    [InlineData("version")]
    [InlineData("relative")]
    public async Task Hostile_or_malformed_requests_are_refused_before_any_tool_runs(string kind)
    {
        var request = kind switch
        {
            "package" => Request(p => p.Add("git; rm -rf /")),
            "root" => Request() with { AgentRoots = ["/ok", "/a/../b"] },
            "hash" => Request() with { BaseImageSha256 = "xyz" },
            "version" => Request() with { GuestAgentVersion = "1.0'; touch /x; '" },
            _ => Request() with { OutputDirectory = "out" },
        };
        var result = await Builder().BuildAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(GuestImageBuildOutcome.InvalidRequest, result.Outcome);
        Assert.Empty(_runner.Calls);
    }

    [Fact]
    public async Task A_windows_request_is_not_supported_by_the_linux_builder_and_the_seam_says_so()
    {
        var linux = await Builder().BuildAsync(Request() with { Os = VmGuestOs.Windows }, TestContext.Current.CancellationToken);
        var windows = await new WindowsGuestImageBuilder().BuildAsync(Request() with { Os = VmGuestOs.Windows }, TestContext.Current.CancellationToken);
        Assert.Equal(GuestImageBuildOutcome.NotSupported, linux.Outcome);
        Assert.Equal(GuestImageBuildOutcome.NotSupported, windows.Outcome);
    }

    [Fact]
    public async Task Verification_catches_a_tampered_image_a_writable_image_and_a_wrong_agent_version()
    {
        var builder = Builder();
        var built = await builder.BuildAsync(Request(), TestContext.Current.CancellationToken);
        Assert.True((await builder.VerifyAsync(built.SealRecordPath!, "0.1.1", TestContext.Current.CancellationToken)).IsSuccess);

        var wrongAgent = await builder.VerifyAsync(built.SealRecordPath!, "0.2.0", TestContext.Current.CancellationToken);
        Assert.Equal(GuestImageBuildOutcome.VerificationFailed, wrongAgent.Outcome);

        var fs = new PhysicalImageFileSystem();
        fs.SetReadOnly(built.ImagePath!, false);
        var writable = await builder.VerifyAsync(built.SealRecordPath!, "0.1.1", TestContext.Current.CancellationToken);
        Assert.Equal(GuestImageBuildOutcome.VerificationFailed, writable.Outcome);
        Assert.Contains("writable", writable.Message);

        await File.AppendAllTextAsync(built.ImagePath!, "x", TestContext.Current.CancellationToken);
        var tampered = await builder.VerifyAsync(built.SealRecordPath!, "0.1.1", TestContext.Current.CancellationToken);
        Assert.Contains("SHA-256", tampered.Message);
    }

    [Fact]
    public async Task A_seal_record_that_names_another_file_is_refused()
    {
        var builder = Builder();
        var built = await builder.BuildAsync(Request(), TestContext.Current.CancellationToken);
        var text = (await File.ReadAllTextAsync(built.SealRecordPath!, TestContext.Current.CancellationToken)).Replace(".qcow2", "x.qcow2");
        var forged = Path.Combine(_dir, "forged.seal.json");
        await File.WriteAllTextAsync(forged, text, TestContext.Current.CancellationToken);
        Assert.Equal(GuestImageBuildOutcome.VerificationFailed, (await builder.VerifyAsync(forged, "0.1.1", TestContext.Current.CancellationToken)).Outcome);
    }

    [Fact]
    public async Task A_garbage_seal_record_fails_verification()
    {
        var path = Path.Combine(_dir, "bad.seal.json");
        await File.WriteAllTextAsync(path, "not json", TestContext.Current.CancellationToken);
        Assert.Equal(GuestImageBuildOutcome.VerificationFailed, (await Builder().VerifyAsync(path, "0.1.1", TestContext.Current.CancellationToken)).Outcome);
    }
}
